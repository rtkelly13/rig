"""Organise-run tracing: the day-file exporter, retention, the report, and the spans a run emits.

Nothing here touches Chrome: the UIA, win32 and presence seams are replaced, so the
organise flow runs on any platform.
"""

from __future__ import annotations

import json
import sys
import types
from collections.abc import Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import date
from functools import partial
from itertools import count
from pathlib import Path
from typing import Any

import pytest
import typer
from typer.testing import CliRunner

from desktop_manager.chrome import traces
from desktop_manager.chrome.tabs import ChromeTab, ChromeWindow
from rig import tracing

pytestmark = pytest.mark.ci

SEP = "·"
_ids = count(500)


@pytest.fixture
def own_dir(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> Iterator[Path]:
    """Trace straight into a directory of the test's own, as the installed task does."""
    monkeypatch.delenv("SHARED_UTILITIES_TRACE_DIR", raising=False)
    directory = tmp_path / "traces"
    tracing.set_trace_dir(directory)
    yield directory
    tracing.shutdown_tracing()
    tracing.set_trace_dir(None)


def _lines(directory: Path) -> list[dict[str, Any]]:
    return [json.loads(line) for path in sorted(directory.rglob("*.ndjson")) for line in path.read_text().splitlines()]


def _spans(directory: Path) -> list[traces.SpanRecord]:
    return traces.parse_lines(line for path in directory.rglob("*.ndjson") for line in path.read_text().splitlines())


# -- exporter -----------------------------------------------------------------


class TestExporter:
    def test_writes_one_json_envelope_per_line_to_a_dated_file(self, own_dir: Path) -> None:
        with tracing.span("outer", scope="test", count=3) as outer:
            outer.event("check", blocked=True, reason="busy")
            with tracing.span("inner", scope="test"):
                pass
        tracing.flush()

        files = list(own_dir.iterdir())
        assert len(files) == 1
        assert traces.trace_files(own_dir)[0].path == files[0]
        envelopes = _lines(own_dir)
        spans = [s for e in envelopes for r in e["resourceSpans"] for sc in r["scopeSpans"] for s in sc["spans"]]
        by_name = {span["name"]: span for span in spans}
        assert by_name["inner"]["parentSpanId"] == by_name["outer"]["spanId"]
        assert by_name["outer"]["attributes"] == [{"key": "count", "value": {"intValue": "3"}}]
        [event] = by_name["outer"]["events"]
        assert event["name"] == "check"
        assert {"key": "reason", "value": {"stringValue": "busy"}} in event["attributes"]

    def test_records_an_exception_event_and_error_status(self, own_dir: Path) -> None:
        with pytest.raises(RuntimeError), tracing.span("boom", scope="test"):
            raise RuntimeError("no chrome")
        tracing.flush()

        [span] = _spans(own_dir)
        assert span.error == "RuntimeError: no chrome"
        [event] = span.events
        assert event.name == "exception"
        assert event.attributes["exception.type"] == "RuntimeError"
        assert "no chrome" in event.attributes["exception.stacktrace"]

    def test_open_spans_flush_as_incomplete_then_the_complete_copy_wins(self, own_dir: Path) -> None:
        with tracing.span("long", scope="test"):
            tracing.flush(include_open=True)
            [snapshot] = _spans(own_dir)
            assert snapshot.incomplete
        tracing.flush()

        [span] = _spans(own_dir)
        assert not span.incomplete
        assert len(_lines(own_dir)) == 2

    def test_the_environment_override_beats_set_trace_dir(self, isolate_trace_output: Path, tmp_path: Path) -> None:
        tracing.set_trace_dir(tmp_path / "ignored")
        try:
            with tracing.span("isolated", scope="test"):
                pass
            tracing.flush()
        finally:
            tracing.set_trace_dir(None)
        assert not (tmp_path / "ignored").exists()
        assert [span.name for span in _spans(isolate_trace_output)] == ["isolated"]

    def test_trace_home_moves_only_the_default_and_set_trace_dir_still_wins(
        self, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
    ) -> None:
        monkeypatch.delenv("SHARED_UTILITIES_TRACE_DIR", raising=False)
        monkeypatch.setenv(tracing.TRACE_HOME_ENV, str(tmp_path / "home"))
        tracing.init_tracing("tool")
        try:
            assert tracing.trace_file().parent == tmp_path / "home" / "tool"
            tracing.set_trace_dir(tmp_path / "own")
            assert tracing.trace_file().parent == tmp_path / "own"
        finally:
            tracing.set_trace_dir(None)
            tracing.init_tracing("shared-utilities")

    def test_tracing_off_writes_nothing(self, own_dir: Path, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setenv("SHARED_UTILITIES_TRACING", "0")
        with tracing.span("quiet", scope="test"):
            tracing.flush(include_open=True)
        tracing.flush()
        assert not own_dir.exists()


# -- retention ----------------------------------------------------------------


def _day_files(directory: Path, *days: str) -> None:
    directory.mkdir(parents=True, exist_ok=True)
    for day in days:
        (directory / f"{day}.ndjson").write_text("{}\n")


class TestPrune:
    TODAY = date(2026, 10, 6)

    def test_deletes_files_more_than_thirty_days_old(self, tmp_path: Path) -> None:
        _day_files(tmp_path, "2026-08-01", "2026-09-05", "2026-09-06", "2026-10-06")
        (tmp_path / "notes.txt").write_text("not a trace")

        removed = traces.prune(tmp_path, today=self.TODAY)

        assert [path.name for path in removed] == ["2026-08-01.ndjson", "2026-09-05.ndjson"]
        assert sorted(path.name for path in tmp_path.iterdir()) == [
            "2026-09-06.ndjson",
            "2026-10-06.ndjson",
            "notes.txt",
        ]

    def test_dry_run_lists_without_deleting(self, tmp_path: Path) -> None:
        _day_files(tmp_path, "2026-01-01", "2026-10-01")
        due = traces.prune(tmp_path, today=self.TODAY, dry_run=True)
        assert [path.name for path in due] == ["2026-01-01.ndjson"]
        assert len(list(tmp_path.iterdir())) == 2

    def test_daily_prune_runs_once_a_day(self, tmp_path: Path) -> None:
        _day_files(tmp_path, "2026-01-01")
        assert [p.name for p in traces.prune_daily(tmp_path, today=self.TODAY) or []] == ["2026-01-01.ndjson"]
        _day_files(tmp_path, "2026-01-02")
        assert traces.prune_daily(tmp_path, today=self.TODAY) is None
        assert (tmp_path / "2026-01-02.ndjson").exists()
        assert traces.prune_daily(tmp_path, today=date(2026, 10, 7)) == [tmp_path / "2026-01-02.ndjson"]

    def test_daily_prune_of_a_missing_directory_creates_it(self, tmp_path: Path) -> None:
        assert traces.prune_daily(tmp_path / "new", today=self.TODAY) == []

    def test_prune_command(self, tmp_path: Path) -> None:
        from desktop_manager.chrome.cli import chrome_tabs_app

        _day_files(tmp_path, "2020-01-01")
        result = CliRunner().invoke(chrome_tabs_app, ["traces", "prune", "--dry-run", "--dir", str(tmp_path)])
        assert result.exit_code == 0, result.output
        assert "2020-01-01.ndjson" in result.output
        assert (tmp_path / "2020-01-01.ndjson").exists()


# -- report -------------------------------------------------------------------

_SECOND = 1_000_000_000
_BASE = 1_790_000_000 * _SECOND


def _value(value: Any) -> dict[str, Any]:
    if isinstance(value, bool):
        return {"boolValue": value}
    if isinstance(value, int):
        return {"intValue": str(value)}
    if isinstance(value, float):
        return {"doubleValue": value}
    return {"stringValue": str(value)}


def _raw(
    name: str,
    span_id: str,
    *,
    parent: str = "",
    start: float = 0,
    end: float = 1,
    trace: str = "t1",
    error: str = "",
    events: list[tuple[str, float, dict[str, Any]]] | None = None,
    **attrs: Any,
) -> dict[str, Any]:
    raw: dict[str, Any] = {
        "traceId": trace,
        "spanId": span_id,
        "parentSpanId": parent,
        "name": name,
        "startTimeUnixNano": str(_BASE + int(start * _SECOND)),
        "endTimeUnixNano": str(_BASE + int(end * _SECOND)),
        "status": {"code": 2, "message": error} if error else {"code": 1},
        "attributes": [{"key": k.replace("__", "."), "value": _value(v)} for k, v in attrs.items()],
    }
    if events:
        raw["events"] = [
            {
                "name": event,
                "timeUnixNano": str(_BASE + int(at * _SECOND)),
                "attributes": [{"key": k, "value": _value(v)} for k, v in detail.items()],
            }
            for event, at, detail in events
        ]
    return raw


def _envelope(*spans: dict[str, Any]) -> str:
    return json.dumps({"resourceSpans": [{"scopeSpans": [{"scope": {"name": traces.SCOPE}, "spans": list(spans)}]}]})


def _fixture_lines() -> list[str]:
    """Three runs: grouped after a wait, deferred, and one killed mid-wait (incomplete)."""
    checks = [
        ("check", 2, {"blocked": True, "reason": "the machine was used 12s ago (waits for 1 min idle)"}),
        ("check", 50, {"blocked": True, "reason": "the machine was used 3s ago (waits for 1 min idle)"}),
        ("check", 110, {"blocked": False}),
    ]
    grouped = [
        _raw(
            traces.RUN_SPAN,
            "aaaa000000000001",
            start=0,
            end=130,
            chrome__trigger="scheduled",
            run__outcome="ok",
            group__outcome="grouped",
            group__planned=4,
            group__moved=4,
            tabs__closed=3,
            wait__seconds=108.0,
            wait__checks=3,
            wait__last_block="the machine was used 3s ago (waits for 1 min idle)",
        ),
        _raw("chrome_tabs.read_windows", "r1", parent="aaaa000000000001", start=0, end=1, chrome__windows=2),
        _raw("chrome_tabs.wait_for_idle", "w1", parent="aaaa000000000001", start=2, end=110, events=checks),
        _raw("chrome_tabs.group", "g1", parent="aaaa000000000001", start=110, end=130),
        _raw("chrome_tabs.group_window", "gw1", parent="g1", start=111, end=129, window__number=1),
    ]
    deferred = [
        _raw(
            traces.RUN_SPAN,
            "bbbb000000000002",
            trace="t2",
            start=3600,
            end=3610,
            chrome__trigger="scheduled",
            run__outcome="ok",
            group__outcome="deferred",
            tabs__closed=1,
            wait__seconds=0.0,
            wait__checks=1,
            wait__last_block="the session is locked",
        ),
        _raw(
            "chrome_tabs.wait_for_idle",
            "w2",
            trace="t2",
            parent="bbbb000000000002",
            start=3601,
            end=3601,
            events=[("check", 3601, {"blocked": True, "reason": "the session is locked"})],
        ),
    ]
    killed_open = _raw(traces.RUN_SPAN, "cccc000000000003", trace="t3", start=7200, end=7300, chrome__trigger="manual")
    killed_open["attributes"].append({"key": "span.incomplete", "value": {"boolValue": True}})
    return [_envelope(*grouped), "not json", _envelope(*deferred), _envelope(killed_open)]


class TestReport:
    def test_runs_are_rooted_and_ordered_with_their_descendants(self) -> None:
        found = traces.runs(traces.parse_lines(_fixture_lines()))
        assert [run.id for run in found] == ["aaaa0000", "bbbb0000", "cccc0000"]
        assert {span.name for span in found[0].spans} == {
            "chrome_tabs.read_windows",
            "chrome_tabs.wait_for_idle",
            "chrome_tabs.group",
            "chrome_tabs.group_window",
        }
        assert [run.outcome for run in found] == ["ok", "ok", "incomplete"]
        assert [run.grouping for run in found] == ["grouped", "deferred", "-"]
        assert found[0].blocks == [
            "the machine was used 12s ago (waits for 1 min idle)",
            "the machine was used 3s ago (waits for 1 min idle)",
        ]

    def test_the_complete_copy_of_a_span_replaces_its_snapshot(self) -> None:
        complete = _raw(traces.RUN_SPAN, "dddd000000000004", end=5, run__outcome="ok")
        snapshot = _raw(traces.RUN_SPAN, "dddd000000000004", end=2, span__incomplete=True)
        for lines in ([_envelope(snapshot), _envelope(complete)], [_envelope(complete), _envelope(snapshot)]):
            [run] = traces.runs(traces.parse_lines(lines))
            assert run.outcome == "ok"
            assert run.root.seconds == 5

    def test_summary_aggregates_outcomes_waits_and_folds_block_reasons(self) -> None:
        summary = traces.summarise(traces.runs(traces.parse_lines(_fixture_lines())))
        assert (summary.runs, summary.completed, summary.ok, summary.incomplete) == (3, 2, 2, 1)
        assert summary.success_rate == 1.0
        assert summary.grouping == {"grouped": 1, "deferred": 1, "-": 1}
        assert summary.waits == [108.0, 0.0]
        assert summary.closed == 4
        assert summary.blocks == [
            traces.BlockCount("the machine was used Ns ago (waits for N min idle)", 2),
            traces.BlockCount("the session is locked", 1),
        ]
        rendered = "\n".join(traces.render_summary(summary, 7))
        assert "3 runs, 2 completed, 1 incomplete" in rendered
        assert "success rate        100% (2/2)" in rendered

    def test_render_runs_is_newest_first(self) -> None:
        lines = traces.render_runs(traces.runs(traces.parse_lines(_fixture_lines())))
        assert [line.split()[0] for line in lines] == ["cccc0000", "bbbb0000", "aaaa0000"]
        assert "incomplete" in lines[0]
        assert "grouped 4/4" in lines[2]
        assert "the machine was used 3s ago" in lines[2]

    def test_render_tree_nests_children_and_shows_events(self) -> None:
        run = traces.find_run(traces.runs(traces.parse_lines(_fixture_lines())), "aaaa")
        assert run is not None
        tree = traces.render_tree(run)
        names = [line.split()[0] for line in tree if not line.startswith(" " * 4) or "chrome_tabs." in line]
        assert names[0] == traces.RUN_SPAN
        assert any(line.startswith("    chrome_tabs.group_window") for line in tree)
        assert any("- +2.0s check blocked=True" in line for line in tree)

    def test_find_run_defaults_to_the_latest(self) -> None:
        found = traces.runs(traces.parse_lines(_fixture_lines()))
        assert traces.find_run(found, None) is found[-1]
        assert traces.find_run(found, "BBBB") is found[1]
        assert traces.find_run(found, "ffff") is None

    def test_load_spans_keeps_only_the_window_of_days(self, tmp_path: Path) -> None:
        (tmp_path / "2026-10-06.ndjson").write_text(_envelope(_raw(traces.RUN_SPAN, "new0000000000001")) + "\n")
        (tmp_path / "2026-09-01.ndjson").write_text(_envelope(_raw(traces.RUN_SPAN, "old0000000000001")) + "\n")
        recent = traces.load_spans(tmp_path, days=7, today=date(2026, 10, 6))
        assert [span.span_id for span in recent] == ["new0000000000001"]
        assert len(traces.load_spans(tmp_path)) == 2

    def test_cli_commands_read_a_directory(self, tmp_path: Path) -> None:
        from datetime import UTC, datetime

        from desktop_manager.chrome.cli import chrome_tabs_app

        today = datetime.now(UTC).date().isoformat()
        (tmp_path / f"{today}.ndjson").write_text("\n".join(_fixture_lines()) + "\n")
        runner = CliRunner()

        listed = runner.invoke(chrome_tabs_app, ["traces", "runs", "--dir", str(tmp_path)])
        assert listed.exit_code == 0, listed.output
        assert "aaaa0000" in listed.output

        as_json = runner.invoke(chrome_tabs_app, ["traces", "runs", "--json", "--dir", str(tmp_path)])
        assert [row["id"] for row in json.loads(as_json.output)][0] == "cccc0000"

        shown = runner.invoke(chrome_tabs_app, ["traces", "show", "aaaa", "--dir", str(tmp_path)])
        assert shown.exit_code == 0, shown.output
        assert "chrome_tabs.wait_for_idle" in shown.output

        missing = runner.invoke(chrome_tabs_app, ["traces", "show", "ffff", "--dir", str(tmp_path)])
        assert missing.exit_code == 1

        summary = runner.invoke(chrome_tabs_app, ["traces", "summary", "--dir", str(tmp_path)])
        assert summary.exit_code == 0, summary.output
        assert "3 runs" in summary.output


# -- the organise flow ----------------------------------------------------------


def _pr_window(hwnd: int, *numbers: int) -> ChromeWindow:
    tabs = tuple(
        ChromeTab(
            runtime_id=(42, hwnd, next(_ids)),
            window_hwnd=hwnd,
            index=index,
            name=f"Change {number}",
            title=f"Change {number} by rtkelly13 {SEP} Pull Request #{number} {SEP} sentricmusic/data-platform",
            selected=index == 0,
            pinned=False,
            loaded=True,
            audible=False,
        )
        for index, number in enumerate(numbers)
    )
    return ChromeWindow(
        hwnd=hwnd,
        title="w",
        profile_dir="Profile 4",
        profile_name="Ryan",
        age_rank=hwnd,
        minimized=False,
        desktop_number=1,
        tabs=tabs,
    )


@dataclass(frozen=True)
class _Deleted:
    deleted: bool
    detail: str
    tabs: tuple[str, ...] = ()


@dataclass(frozen=True)
class _Grouped:
    grouped: bool = True
    detail: str = "ok"


class _FakeUia:
    windows: list[ChromeWindow] = []
    desktop: _FakeDesktops

    def list_windows(self) -> list[ChromeWindow]:
        return list(self.windows)

    def foreground_window(self) -> int:
        return 0

    @contextmanager
    def foreground(self, hwnd: int, *, timeout_seconds: float = 2.0) -> Iterator[bool]:
        yield True

    def group_tab(self, tab: ChromeTab, **_: Any) -> _Grouped:
        return _Grouped()

    def restore_selection(self, before: Any, *, fallbacks: Any = None) -> dict[int, Any]:
        return {}

    saved: list[Any] = []
    deletes: list[Any] = []

    def saved_groups(self, hwnd: int, profile: str) -> list[Any]:
        return list(self.saved)

    def delete_saved_group(self, hwnd: int, profile: str, title: str) -> Any:
        outcome = self.deletes.pop(0)
        if outcome.deleted:
            type(self).saved = [group for group in self.saved if group.title != title or group.opened]
        return outcome


class _FakeDesktops:
    def __init__(self) -> None:
        self.current = 1
        self.went: list[int] = []

    def go(self, number: int) -> None:
        self.went.append(number)
        self.current = number


class _NoInput:
    def mark(self) -> None:
        pass

    def user_moved(self) -> bool:
        return False


class _InputFor:
    """An InputWatch whose first `attempts` grouping attempts each see input at once."""

    attempts = 0

    def mark(self) -> None:
        pass

    def user_moved(self) -> bool:
        if type(self).attempts > 0:
            type(self).attempts -= 1
            return True
        return False


@pytest.fixture
def chrome(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> Iterator[type[_FakeUia]]:
    """Replace every Windows seam the organise flow touches."""
    from desktop_manager.chrome import backend, history, presence

    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path))
    monkeypatch.setitem(sys.modules, "desktop_manager.chrome.uia", types.SimpleNamespace(ChromeUia=_FakeUia))
    # The real driver for this platform must never be reached: on macOS it drives the live browser.
    monkeypatch.setattr(backend, "get_driver", _FakeUia)
    desktop = _FakeDesktops()
    desktops = types.SimpleNamespace(
        get_current_desktop_number=lambda: desktop.current,
        go_to_desktop_number=desktop.go,
        get_window_desktop_number=lambda hwnd: 1,
        move_window_to_desktop_number=lambda hwnd, number: None,
    )
    monkeypatch.setitem(sys.modules, "desktop_manager.win32.desktops", desktops)
    # The seam reports no desktops on macOS; fake it too so the flow is the same everywhere.
    monkeypatch.setattr(backend, "current_desktop", lambda: desktop.current)
    monkeypatch.setattr(backend, "go_to_desktop", desktop.go)
    monkeypatch.setattr(backend, "window_desktop", lambda hwnd: 1)
    monkeypatch.setattr(backend, "move_window_to_desktop", lambda hwnd, number: None)
    monkeypatch.setattr(backend, "window_exists", lambda hwnd: True)
    monkeypatch.setattr(_FakeUia, "desktop", desktop, raising=False)
    monkeypatch.setitem(
        sys.modules, "win32gui", types.SimpleNamespace(GetForegroundWindow=lambda: 0, IsWindow=lambda hwnd: True)
    )
    monkeypatch.setattr(history, "hosts_by_title", lambda profile_dir, titles: {})
    monkeypatch.setattr(presence, "session_locked", lambda: False)
    monkeypatch.setattr(presence, "devices_in_use", lambda: [])
    monkeypatch.setattr(presence, "InputWatch", _NoInput)
    monkeypatch.setattr(_FakeUia, "windows", [_pr_window(1001, 11, 12, 13)])
    yield _FakeUia
    tracing.shutdown_tracing()
    tracing.set_trace_dir(None)


def _organise(**overrides: Any) -> None:
    from desktop_manager.chrome.cli import organise

    options: dict[str, Any] = {
        "dry_run": False,
        "profile": None,
        "github": False,
        "sites": True,
        "min_size": 2,
        "unattended": True,
        "idle_minutes": 1.0,
        "wait_minutes": 45.0,
        "this_desktop": False,
        "consolidate": False,
        "trigger": "scheduled",
    }
    organise.__wrapped__(**{**options, **overrides})  # pyright: ignore[reportFunctionMemberAccess]


def _run(isolate_trace_output: Path) -> traces.Run:
    tracing.shutdown_tracing()
    [run] = traces.runs(_spans(isolate_trace_output))
    return run


class TestOrganiseFlow:
    def test_an_unattended_run_emits_the_whole_span_tree(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        idle = iter([5.0, 20.0])
        monkeypatch.setattr(presence, "idle_seconds", lambda: next(idle, 600.0))
        clock = [0.0]

        def sleep(seconds: float) -> None:
            clock[0] += seconds

        monkeypatch.setattr(
            presence,
            "wait_until_clear",
            partial(presence.wait_until_clear, sleep=sleep, clock=lambda: clock[0]),
        )

        _organise()

        run = _run(isolate_trace_output)
        names = [span.name for span in sorted(run.spans, key=lambda span: span.start_ns)]
        assert [name for name in names if name != "chrome_tabs.read_windows"] == [
            "chrome_tabs.plan_closes",
            "chrome_tabs.close_tabs",
            "chrome_tabs.plan_grouping",
            "chrome_tabs.wait_for_idle",
            "chrome_tabs.plan_grouping",
            "chrome_tabs.group",
            "chrome_tabs.group_window",
        ]
        reads = sorted(
            (span for span in run.spans if span.name == "chrome_tabs.read_windows"), key=lambda s: s.start_ns
        )
        phases = [span.attributes.get("read.phase") for span in reads]
        assert phases[:2] == ["initial", "regroup"]
        assert "wait_check" in phases
        assert phases[-1] == "replan"

        root = run.root
        assert root.attributes.get("chrome.trigger") == "scheduled"
        assert root.attributes.get("chrome.unattended") is True
        assert root.attributes.get("run.outcome") == "ok"
        assert root.attributes.get("group.outcome") == "grouped"
        assert (root.attributes.get("group.planned"), root.attributes.get("group.moved")) == (3, 3)
        assert root.attributes.get("wait.outcome") == "clear"
        assert root.attributes.get("wait.checks") == 3
        assert len(run.blocks) == 2

        [wait] = [span for span in run.spans if span.name == "chrome_tabs.wait_for_idle"]
        assert [event.attributes["blocked"] for event in wait.events] == [True, True, False]
        [window] = [span for span in run.spans if span.name == "chrome_tabs.group_window"]
        assert window.attributes.get("group.moved") == 3

    def test_input_pauses_grouping_with_a_note_and_it_goes_again_once_left_alone(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence, unattended

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        monkeypatch.setattr(presence, "InputWatch", _InputFor)
        monkeypatch.setattr(_InputFor, "attempts", 1)
        notes: list[object] = []
        monkeypatch.setattr(unattended, "show_paused_note", lambda **kwargs: notes.append(kwargs))

        _organise()

        run = _run(isolate_trace_output)
        assert len(notes) == 1
        assert run.root.attributes.get("run.outcome") == "ok"
        assert run.root.attributes.get("group.outcome") == "grouped"
        assert (run.root.attributes.get("group.moved"), run.root.attributes.get("group.retries")) == (3, 1)
        reads = sorted(
            (span for span in run.spans if span.name == "chrome_tabs.read_windows"), key=lambda s: s.start_ns
        )
        assert [span.attributes.get("read.phase") for span in reads][-2:] == ["wait_check", "retry"]

    def test_input_that_keeps_coming_leaves_grouping_to_the_next_run_without_failing(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence, unattended

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        monkeypatch.setattr(presence, "InputWatch", _InputFor)
        monkeypatch.setattr(_InputFor, "attempts", 99)
        notes: list[object] = []
        monkeypatch.setattr(unattended, "show_paused_note", lambda **kwargs: notes.append(kwargs))

        _organise()

        run = _run(isolate_trace_output)
        assert len(notes) == unattended.INPUT_RETRIES
        assert run.root.attributes.get("run.outcome") == "ok"
        assert run.root.attributes.get("group.outcome") == "interrupted"
        assert run.root.attributes.get("group.retries") == unattended.INPUT_RETRIES
        assert run.root.attributes.get("group.stopped") == "keyboard or mouse input again after 2 retries"

    def test_grouping_that_fails_by_itself_fails_an_unattended_run(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        import typer

        from desktop_manager.chrome import presence, unattended

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        monkeypatch.setattr(_FakeUia, "group_tab", lambda self, tab, **_: _Grouped(False, "menu never opened"))
        notes: list[object] = []
        monkeypatch.setattr(unattended, "show_paused_note", lambda **kwargs: notes.append(kwargs))

        with pytest.raises(typer.Exit):
            _organise()

        run = _run(isolate_trace_output)
        assert notes == []
        assert run.root.attributes.get("run.outcome") == "failed"
        assert run.root.attributes.get("group.outcome") == "stopped"
        assert run.root.attributes.get("group.retries") == 0

    def test_a_live_call_leaves_chrome_alone(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        monkeypatch.setattr(presence, "devices_in_use", lambda: ["microphone"])

        _organise()

        run = _run(isolate_trace_output)
        assert run.root.attributes.get("run.outcome") == "skipped_live"
        assert "microphone" in str(run.root.attributes.get("run.skipped"))
        assert [span.name for span in run.spans if span.name != "chrome_tabs.read_windows"] == []

    def test_a_tab_that_would_not_close_warns_without_failing_the_run(
        self,
        chrome: type[_FakeUia],
        isolate_trace_output: Path,
        monkeypatch: pytest.MonkeyPatch,
        capsys: pytest.CaptureFixture[str],
    ) -> None:
        from desktop_manager.chrome import pr_prune, presence

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        stuck = types.SimpleNamespace(item=types.SimpleNamespace(label="rtkelly13/shared-utilities#236"))
        monkeypatch.setattr(
            pr_prune,
            "apply_plans",
            lambda *_, **__: [pr_prune.AppliedClose(stuck, False, "tab is still present", 0.1)],  # pyright: ignore[reportArgumentType]
        )

        _organise()

        run = _run(isolate_trace_output)
        assert run.root.attributes.get("run.outcome") == "partial"
        assert (run.root.attributes.get("tabs.closed"), run.root.attributes.get("tabs.close_failed")) == (0, 1)
        assert capsys.readouterr().out.splitlines()[-1] == "Warning: 1 tab(s) not closed; the next run tries again"

    def test_grouping_that_switched_desktops_switches_back(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)

        def group_tab(self: _FakeUia, tab: ChromeTab, **_: Any) -> _Grouped:
            self.desktop.current = 3
            return _Grouped()

        monkeypatch.setattr(_FakeUia, "group_tab", group_tab)

        _organise()

        assert (chrome.desktop.current, chrome.desktop.went) == (1, [1])
        run = _run(isolate_trace_output)
        [restored] = [span for span in run.spans if span.name == "chrome_tabs.restore_desktop"]
        assert (restored.attributes.get("desktop.from"), restored.attributes.get("desktop.to")) == (3, 1)

    def test_a_run_that_stays_on_its_desktop_does_not_switch(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)

        _organise()

        assert chrome.desktop.went == []

    def test_a_run_that_created_a_group_consolidates_saved_groups(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)

        _organise(consolidate=True)

        run = _run(isolate_trace_output)
        assert run.root.attributes.get("saved.consolidate") == "ran"
        [consolidating] = [span for span in run.spans if span.name == "chrome_tabs.consolidate_saved"]
        assert (consolidating.attributes.get("saved.planned"), consolidating.attributes.get("saved.deleted")) == (0, 0)

    def test_a_run_that_created_no_group_leaves_saved_groups_alone(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "session_locked", lambda: True)

        _organise(consolidate=True, wait_minutes=0.0)

        run = _run(isolate_trace_output)
        assert run.root.attributes.get("saved.consolidate") == "no_new_groups"
        assert "chrome_tabs.consolidate_saved" not in {span.name for span in run.spans}

    def test_an_incomplete_consolidation_is_retried_without_a_new_group(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence
        from desktop_manager.chrome.saved_groups import SavedGroup

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        profile = chrome.windows[0].profile_key
        saved = [SavedGroup(profile, "Google", True, 0), SavedGroup(profile, "Google", False, 1)]
        monkeypatch.setattr(chrome, "saved", saved)
        failed = _Deleted(False, "chip still on the bar")
        done = _Deleted(True, "deleted")
        monkeypatch.setattr(chrome, "deletes", [failed, done])

        with pytest.raises(typer.Exit):
            _organise(consolidate=True)
        monkeypatch.setattr(presence, "session_locked", lambda: True)
        _organise(consolidate=True, wait_minutes=0.0)
        _organise(consolidate=True, wait_minutes=0.0)
        _organise(consolidate=True, wait_minutes=0.0)

        tracing.shutdown_tracing()
        runs = sorted(traces.runs(_spans(isolate_trace_output)), key=lambda run: run.root.start_ns)
        assert [run.root.attributes.get("saved.consolidate") for run in runs] == [
            "ran",
            "pending",
            "pending",
            "no_new_groups",
        ]
        assert [run.root.attributes.get("saved.deleted") for run in runs] == [0, 1, 0, None]

    def test_a_pending_profile_that_was_not_scanned_stays_pending(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence
        from desktop_manager.chrome.saved_consolidation import consolidation_marker

        monkeypatch.setattr(presence, "session_locked", lambda: True)
        consolidation_marker().parent.mkdir(parents=True, exist_ok=True)
        consolidation_marker().write_text("Closed Profile\n", encoding="utf-8")

        _organise(consolidate=True, wait_minutes=0.0)

        assert _run(isolate_trace_output).root.attributes.get("saved.consolidate") == "pending"
        assert consolidation_marker().read_text(encoding="utf-8") == "Closed Profile\n"

    def test_a_consolidation_that_raises_is_retried(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence
        from desktop_manager.chrome.saved_consolidation import consolidation_marker

        def broken(self: _FakeUia, hwnd: int, profile: str) -> list[Any]:
            raise OSError("UIA is gone")

        monkeypatch.setattr(presence, "idle_seconds", lambda: 600.0)
        monkeypatch.setattr(_FakeUia, "saved_groups", broken)
        with pytest.raises(OSError, match="UIA is gone"):
            _organise(consolidate=True)

        assert consolidation_marker().read_text(encoding="utf-8") == f"{chrome.windows[0].profile_key}\n"

    def test_a_locked_machine_with_no_wait_defers_grouping(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from desktop_manager.chrome import presence

        monkeypatch.setattr(presence, "session_locked", lambda: True)

        _organise(wait_minutes=0.0)

        run = _run(isolate_trace_output)
        assert run.grouping == "deferred"
        assert run.root.attributes.get("wait.outcome") == "no_wait"
        assert run.blocks == ["the session is locked"]
        assert "chrome_tabs.group" not in {span.name for span in run.spans}

    def test_a_dry_run_is_traced_too(self, chrome: type[_FakeUia], isolate_trace_output: Path) -> None:
        _organise(dry_run=True, unattended=False, trigger="manual")

        run = _run(isolate_trace_output)
        assert run.outcome == "dry_run"
        assert run.root.attributes.get("group.planned") == 3
        assert {span.name for span in run.spans} == {
            "chrome_tabs.read_windows",
            "chrome_tabs.plan_closes",
            "chrome_tabs.plan_grouping",
        }

    def test_github_lookups_parent_under_resolve_across_the_thread_pool(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from rig import github_prs

        monkeypatch.setattr(github_prs, "run_gh", lambda query: github_prs.GhResult(1, "", "HTTP 502"))

        _organise(dry_run=True, unattended=False, github=True)

        run = _run(isolate_trace_output)
        [resolve] = [span for span in run.spans if span.name == "chrome_tabs.resolve_prs"]
        assert (resolve.attributes.get("github.prs"), resolve.attributes.get("github.repos")) == (3, 1)
        assert resolve.attributes.get("github.failed_repos") == ["sentricmusic/data-platform"]
        queries = [span for span in run.spans if span.name == "github.graphql"]
        assert queries
        assert {span.parent_id for span in queries} == {resolve.span_id}
        assert all(span.attributes.get("github.repo") == "sentricmusic/data-platform" for span in queries)
        assert all(span.error == "HTTP 502" for span in queries)

    def test_a_failing_run_records_the_exception(
        self, chrome: type[_FakeUia], isolate_trace_output: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        def broken(self: _FakeUia) -> list[ChromeWindow]:
            raise OSError("UIA is gone")

        monkeypatch.setattr(_FakeUia, "list_windows", broken)
        with pytest.raises(OSError, match="UIA is gone"):
            _organise()

        run = _run(isolate_trace_output)
        assert run.outcome == "error"
        [read] = run.spans
        assert read.name == "chrome_tabs.read_windows"
        assert read.events[0].attributes["exception.type"] == "OSError"
