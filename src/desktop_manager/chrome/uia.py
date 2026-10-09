# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false, reportUnknownParameterType=false, reportMissingParameterType=false, reportUnnecessaryCast=false, reportMissingModuleSource=false
"""Drive Chrome's tab strip through UI Automation, with no extension.

The reusable "PC control" layer for Chrome: list every browser window's tabs
and their groups, select one, close one, add one to a tab group, and put each
window's selection back afterwards. Callers decide *what* to act on; this
module only knows how to do it safely.

Everything except grouping is pure UIA and needs no focus. Grouping is the one
exception: Chrome exposes no UIA pattern for it, so `group_tab` right-clicks the
tab, picks "Add tab to group" from the context menu, and types a new group's
name. It runs only on a foreground window (see `foreground`), checks that the
click point really lands on the tab, and presses Escape on any surprise.

Lessons that shaped it, each learned the hard way against a live browser:

- **Windows come from EnumWindows, not the UIA root.** The root's children omit
  windows cloaked on other virtual desktops. Top-level `Chrome_WidgetWin_1`
  windows are enumerated by handle instead, filtered to `chrome.exe` because
  Slack, Docker Desktop and 1Password use the same window class. Every Chrome
  profile shares one browser process, so this covers them all.
- **Tabs are searched inside the tab strip only.** A descendant search for
  TabItem also finds in-page tabs (GitHub's Write/Preview) once a page's
  accessibility tree is built, and walking the page trees is what makes a
  whole-window search slow. The strip is found breadth-first with every
  Document subtree pruned.
- **Closing is select-then-invoke.** With many tabs Chrome hides the close
  button of every inactive tab, so an unselected tab has no children. Selecting
  it exposes a `TabCloseButton`; the button is invoked only while the tab is
  still selected. This works on minimised windows and on other desktops without
  stealing focus. Injected Ctrl+W never reached Chrome, so there is no keyboard
  fallback.
- **Identity is the UIA RuntimeId**, never the index (it shifts after every
  close) or the selection (selecting to close changes it). Every close
  re-finds its tab by RuntimeId and re-checks the title before acting.
- **Closing a group's last tab asks first.** Chrome shows "Close tab and delete
  group?" in a bubble hosted in a child HWND of the browser window, not under
  the window's root element. `close_tab` finds it through EnumChildWindows and
  confirms "Delete group", because the group would otherwise be left empty.
- **Group membership comes from the raw tree.** A grouped tab's raw parent is a
  `TabGroupView` whose `TabGroupHeaderView` names the group. The tab's own
  "Part of group" name suffix goes stale after a rename, so it is stripped.
- **Clicks are checked with WindowFromPoint, not ElementFromPoint.** Over the
  vertical tab strip, ElementFromPoint returns a `ShadowFrameView` overlay.
- **Saved groups are bookmarks-bar chips, deleted through their menu.** Each
  `SavedTabGroupButton` opens its context menu through UIA's `ShowContextMenu`
  with no mouse, even on a background window. Never Invoke a closed chip: that
  reopens the group with its old tabs. The bar's overflow ("Tab groups") opens
  only on a foreground window, so chips that do not fit are not read.
"""

from __future__ import annotations

import ctypes
import re
import time
from collections import deque
from collections.abc import Callable, Generator, Iterable, Mapping
from contextlib import contextmanager, suppress
from dataclasses import dataclass
from typing import Any, cast

from desktop_manager.chrome.saved_groups import SavedGroup, parse_chip_name
from desktop_manager.chrome.tabs import ChromeTab, ChromeWindow, TabGroup, parse_group_header, parse_tab_name

CHROME_WINDOW_CLASS = "Chrome_WidgetWin_1"
CHROME_PROCESS_NAME = "chrome.exe"
#: Accessible names Chrome gives a tab's close button. English only; extend for other UI languages.
CLOSE_BUTTON_NAMES = frozenset({"Close"})

_TAB_STRIP_CLASS = "TabStripView"
_TAB_CLASS = "TabView"
_CLOSE_BUTTON_CLASS = "TabCloseButton"
_ROOT_VIEW_CLASS = "BrowserRootView"
_GROUP_VIEW_CLASS = "TabGroupView"
_BUBBLE_BUTTON_CLASS = "BubbleMenuItemButton"
_UNGROUP_DIALOG_TITLE = "Ungroup tab group?"
_DIALOG_SETTLE_SECONDS = 0.8
_GROUP_HEADER_CLASS = "TabGroupHeaderView"
#: The new-group bubble's title box is a `TabGroupEditorBubbleView::TitleField`.
_TITLE_FIELD_CLASS_HINT = "TitleField"
#: A tab-modal bubble (such as the delete-group question) hangs off the window root in its own `RootView`.
_DIALOG_ROOT_CLASS = "RootView"
_DELETE_GROUP_QUESTION = "Close tab and delete group?"
_DELETE_GROUP_BUTTON = "Delete group"
_SAVED_BAR_CLASS = "SavedTabGroupBar"
_SAVED_CHIP_CLASS = "SavedTabGroupButton"
_TABS_IN_GROUP_ITEM = "tabs in group"
#: Chrome takes seconds to drop a deleted saved group's chip from the bar.
_SAVED_DELETE_SECONDS = 15.0
_STRIP_SEARCH_MAX_DEPTH = 12
_POLL_SECONDS = 0.05

_PROFILE_DIR_PATTERN = re.compile(r'--profile-directory=(?:"([^"]+)"|(\S+))')


@dataclass(frozen=True)
class CloseOutcome:
    closed: bool
    detail: str
    seconds: float


@dataclass(frozen=True)
class GroupOutcome:
    grouped: bool
    detail: str
    seconds: float


@dataclass(frozen=True)
class SavedDeleteOutcome:
    deleted: bool
    detail: str
    #: The saved group's tab titles, as its menu listed them before the delete.
    tabs: tuple[str, ...]
    seconds: float


def profile_dir_from_relaunch_command(command: str | None) -> str | None:
    """Pull `--profile-directory` out of a window's relaunch command.

    Chrome only stamps the flag on a window when more than one profile exists;
    a single-profile install relaunches the default profile.
    """
    if not command:
        return None
    match = _PROFILE_DIR_PATTERN.search(command)
    if match is None:
        return "Default"
    return match.group(1) or match.group(2)


def profile_name_from_relaunch_display_name(display_name: str | None) -> str | None:
    """ "Ryan (believe) - Chrome" -> "Ryan (believe)"."""
    if not display_name:
        return None
    return display_name.removesuffix(" - Chrome").removesuffix(" - Google Chrome").strip() or None


class ChromeUia:
    """A UIA session against the running Chrome. Windows only; construct once per command."""

    def __init__(self) -> None:
        from desktop_manager.win32 import ensure_windows

        ensure_windows()
        import comtypes.client

        comtypes.client.GetModule("UIAutomationCore.dll")
        from comtypes.gen import UIAutomationClient

        self._u: Any = UIAutomationClient
        self._uia: Any = comtypes.client.CreateObject(
            UIAutomationClient.CUIAutomation, interface=UIAutomationClient.IUIAutomation
        )
        self._walker: Any = self._uia.ControlViewWalker
        self._tab_condition: Any = self._uia.CreateAndCondition(
            self._uia.CreatePropertyCondition(
                UIAutomationClient.UIA_ControlTypePropertyId, UIAutomationClient.UIA_TabItemControlTypeId
            ),
            self._uia.CreatePropertyCondition(UIAutomationClient.UIA_ClassNamePropertyId, _TAB_CLASS),
        )
        self._close_condition: Any = self._uia.CreateAndCondition(
            self._uia.CreatePropertyCondition(
                UIAutomationClient.UIA_ControlTypePropertyId, UIAutomationClient.UIA_ButtonControlTypeId
            ),
            self._uia.CreatePropertyCondition(UIAutomationClient.UIA_ClassNamePropertyId, _CLOSE_BUTTON_CLASS),
        )
        self._strips: dict[int, Any] = {}

    # --- reading ---------------------------------------------------------------------------------

    def list_windows(self) -> list[ChromeWindow]:
        """Every Chrome browser window with its tabs, on every desktop and profile, oldest first."""
        windows: list[ChromeWindow] = []
        for enum_index, hwnd in enumerate(chrome_window_handles()):
            window = self._read_window(hwnd, enum_index)
            if window is not None:
                windows.append(window)
        windows.sort(key=lambda window: (window.age_rank, window.hwnd))
        return windows

    def _read_window(self, hwnd: int, enum_index: int) -> ChromeWindow | None:
        import win32gui

        from desktop_manager.win32 import get_window_desktop_number

        try:
            root = self._uia.ElementFromHandle(hwnd)
        except Exception:
            return None
        strip = self._find_tab_strip(hwnd, root)
        if strip is None:  # an app window or popup: no tab strip, nothing to manage
            return None
        profile_dir, profile_name = window_profile(hwnd)
        return ChromeWindow(
            hwnd=hwnd,
            title=cast(str, win32gui.GetWindowText(hwnd)),
            profile_dir=profile_dir,
            profile_name=profile_name,
            age_rank=self._age_rank(root, enum_index),
            minimized=bool(win32gui.IsIconic(hwnd)),
            desktop_number=get_window_desktop_number(hwnd),
            tabs=tuple(self._read_tabs(hwnd, strip)),
            rect=_window_rect(hwnd),
            monitor=_monitor_origin(hwnd),
        )

    def read_window(self, hwnd: int) -> ChromeWindow | None:
        """One window afresh, as `list_windows` would read it (its age rank aside)."""
        return self._read_window(hwnd, 0)

    def _read_tabs(self, hwnd: int, strip: Any) -> list[ChromeTab]:
        tabs: list[ChromeTab] = []
        for index, element in enumerate(self._tab_elements(strip)):
            name = cast(str, element.CurrentName or "")
            parsed = parse_tab_name(name)
            tabs.append(
                ChromeTab(
                    runtime_id=tuple(element.GetRuntimeId()),
                    window_hwnd=hwnd,
                    index=index,
                    name=name,
                    title=parsed.title,
                    selected=self._is_selected(element),
                    pinned=self._is_pinned(element, strip),
                    loaded=parsed.loaded,
                    audible=parsed.audible,
                    alerts=parsed.alerts,
                    memory_mb=parsed.memory_mb,
                    group=self._group_of(element),
                )
            )
        return tabs

    def _group_of(self, element: Any) -> TabGroup | None:
        """The group whose `TabGroupView` holds the tab, titled from the group's header.

        The tab's own "Part of group ..." suffix is not used: Chrome leaves it stale
        after a rename. The group view only shows up in the raw view.
        """
        raw = self._uia.RawViewWalker
        parent = raw.GetParentElement(element)
        if not parent or parent.CurrentClassName != _GROUP_VIEW_CLASS:
            return None
        child = raw.GetFirstChildElement(parent)
        while child:
            if child.CurrentClassName == _GROUP_HEADER_CLASS:
                title = parse_group_header(cast(str, child.CurrentName or ""))
                if title is None:
                    return None
                return TabGroup(runtime_id=tuple(parent.GetRuntimeId()), title=title)
            child = raw.GetNextSiblingElement(child)
        return None

    def _tab_elements(self, strip: Any) -> list[Any]:
        found = strip.FindAll(self._u.TreeScope_Descendants, self._tab_condition)
        return [found.GetElement(i) for i in range(found.Length)]

    def _find_tab_strip(self, hwnd: int, root: Any) -> Any | None:
        """The window's tab strip, cached per window while its element stays live."""
        cached = self._strips.get(hwnd)
        if cached is not None:
            try:
                cached.CurrentClassName  # noqa: B018 - touch it to prove the element is still live
            except Exception:
                del self._strips[hwnd]
            else:
                return cached
        strip = self._find_view(root, _TAB_STRIP_CLASS)
        if strip is not None:
            self._strips[hwnd] = strip
        return strip

    def _find_view(self, root: Any, class_name: str) -> Any | None:
        """Breadth-first search for a browser view by class that never descends into web content."""
        queue: deque[tuple[Any, int]] = deque([(root, 0)])
        while queue:
            element, depth = queue.popleft()
            if depth >= _STRIP_SEARCH_MAX_DEPTH:
                continue
            child = self._walker.GetFirstChildElement(element)
            while child:
                if child.CurrentClassName == class_name:
                    return child
                if child.CurrentControlType != self._u.UIA_DocumentControlTypeId:
                    queue.append((child, depth + 1))
                child = self._walker.GetNextSiblingElement(child)
        return None

    def _age_rank(self, root: Any, enum_index: int) -> int:
        """Chrome's accessibility ids are assigned process-wide in creation order, so the
        root view's id orders windows by age. Falls back to z-order behind every real id."""
        child = self._walker.GetFirstChildElement(root)
        while child:
            if child.CurrentClassName == _ROOT_VIEW_CLASS:
                runtime_id = tuple(child.GetRuntimeId())
                if runtime_id:
                    return int(runtime_id[-1])
            child = self._walker.GetNextSiblingElement(child)
        return 1_000_000_000 + enum_index

    def _is_selected(self, element: Any) -> bool:
        return bool(self._selection_pattern(element).CurrentIsSelected)

    def _selection_pattern(self, element: Any) -> Any:
        pattern = element.GetCurrentPattern(self._u.UIA_SelectionItemPatternId)
        return pattern.QueryInterface(self._u.IUIAutomationSelectionItemPattern)

    def _is_pinned(self, element: Any, strip: Any) -> bool:
        """Pinned tabs sit in a `PinnedTabContainerView` (vertical strip) between the tab and the strip."""
        parent = self._walker.GetParentElement(element)
        for _ in range(4):
            if not parent or self._uia.CompareElements(parent, strip):
                return False
            class_name = cast(str, parent.CurrentClassName or "")
            if "Pinned" in class_name and "Unpinned" not in class_name:
                return True
            parent = self._walker.GetParentElement(parent)
        return False

    # --- acting ----------------------------------------------------------------------------------

    def find_tab_element(self, tab: ChromeTab) -> Any | None:
        """Re-find a tab's live element by RuntimeId. None if it has gone."""
        try:
            root = self._uia.ElementFromHandle(tab.window_hwnd)
        except Exception:
            return None
        strip = self._find_tab_strip(tab.window_hwnd, root)
        if strip is None:
            return None
        for element in self._tab_elements(strip):
            if tuple(element.GetRuntimeId()) == tab.runtime_id:
                return element
        return None

    def select_tab(self, tab: ChromeTab) -> bool:
        element = self.find_tab_element(tab)
        if element is None:
            return False
        self._selection_pattern(element).Select()
        return True

    def close_tab(self, tab: ChromeTab, *, timeout_seconds: float = 3.0) -> CloseOutcome:
        """Select the tab, invoke its close button, and wait for it to leave the strip.

        Refuses - without touching anything - when the tab has gone, its title no
        longer matches what the caller saw, or the close button does not appear.
        Selecting a discarded tab makes Chrome start reloading it before it closes.
        """
        started = time.perf_counter()

        def outcome(closed: bool, detail: str) -> CloseOutcome:
            return CloseOutcome(closed=closed, detail=detail, seconds=time.perf_counter() - started)

        element = self.find_tab_element(tab)
        if element is None:
            return outcome(False, "tab no longer present")
        current_title = parse_tab_name(cast(str, element.CurrentName or "")).title
        if current_title != tab.title:
            return outcome(False, f"title changed to {current_title!r}")

        selection = self._selection_pattern(element)
        selection.Select()
        button = _poll(lambda: self._close_button(element), timeout_seconds)
        if button is None:
            return outcome(False, "close button did not appear after selecting")
        if not selection.CurrentIsSelected:
            return outcome(False, "tab lost selection before close")
        if button.CurrentName not in CLOSE_BUTTON_NAMES:
            return outcome(False, f"unexpected close button name {button.CurrentName!r}")

        grouped = self._group_of(element) is not None
        self._invoke(button)

        def closed_or_confirmed() -> bool | None:
            if self.find_tab_element(tab) is None:
                return True
            if grouped:
                self._confirm_group_delete(tab.window_hwnd)
            return None

        gone = _poll(closed_or_confirmed, timeout_seconds)
        return outcome(bool(gone), "closed" if gone else "invoked close but the tab is still present")

    def _confirm_group_delete(self, hwnd: int) -> None:
        """Closing a group's last tab makes Chrome ask "Close tab and delete group?" in a bubble
        of its own. The group would be left empty, so confirm it."""
        import win32gui

        hosts: list[int] = []
        win32gui.EnumChildWindows(hwnd, lambda child, _: hosts.append(child) or True, 0)
        for host in hosts:
            try:
                element = self._uia.ElementFromHandle(host)
            except Exception:
                continue
            dialog = element.FindFirst(
                self._u.TreeScope_Children,
                self._uia.CreatePropertyCondition(self._u.UIA_ClassNamePropertyId, _DIALOG_ROOT_CLASS),
            )
            if dialog:
                question = dialog.FindFirst(
                    self._u.TreeScope_Descendants,
                    self._uia.CreatePropertyCondition(self._u.UIA_NamePropertyId, _DELETE_GROUP_QUESTION),
                )
                button = dialog.FindFirst(
                    self._u.TreeScope_Descendants,
                    self._uia.CreateAndCondition(
                        self._uia.CreatePropertyCondition(
                            self._u.UIA_ControlTypePropertyId, self._u.UIA_ButtonControlTypeId
                        ),
                        self._uia.CreatePropertyCondition(self._u.UIA_NamePropertyId, _DELETE_GROUP_BUTTON),
                    ),
                )
                if question and button:
                    self._invoke(button)
                    return

    def _close_button(self, element: Any) -> Any | None:
        try:
            button = element.FindFirst(self._u.TreeScope_Children, self._close_condition)
        except Exception:
            return None
        return button or None

    def restore_selection(
        self, before: Iterable[ChromeWindow], *, fallbacks: Mapping[int, ChromeTab] | None = None
    ) -> list[tuple[int, ChromeTab | None]]:
        """Re-select each window's originally selected tab, or its fallback if that tab closed.

        Returns (hwnd, tab re-selected or None) per window. A window whose selected
        tab closed with no fallback keeps whichever neighbour Chrome picked.
        """
        restored: list[tuple[int, ChromeTab | None]] = []
        for window in before:
            selected = window.selected_tab
            candidates = [tab for tab in (selected, (fallbacks or {}).get(window.hwnd)) if tab is not None]
            chosen = next((tab for tab in candidates if self.select_tab(tab)), None)
            restored.append((window.hwnd, chosen))
        return restored

    # --- saved groups (bookmarks bar; no focus needed) ---------------------------------------------

    def saved_groups(self, hwnd: int, profile: str) -> list[SavedGroup]:
        """The saved-group chips on the window's bookmarks bar, left to right. Empty when the
        bar is hidden; chips pushed into the overflow are not included."""
        return [group for group, _ in self._saved_chips(hwnd, profile)]

    def _saved_chips(self, hwnd: int, profile: str) -> list[tuple[SavedGroup, Any]]:
        try:
            bar = self._find_view(self._uia.ElementFromHandle(hwnd), _SAVED_BAR_CLASS)
        except Exception:
            return []
        if bar is None:
            return []
        found = bar.FindAll(
            self._u.TreeScope_Descendants,
            self._uia.CreatePropertyCondition(self._u.UIA_ClassNamePropertyId, _SAVED_CHIP_CLASS),
        )
        chips: list[tuple[SavedGroup, Any]] = []
        for index in range(found.Length):
            element = found.GetElement(index)
            parsed = parse_chip_name(cast(str, element.CurrentName or ""))
            if parsed is not None:
                title, opened = parsed
                chips.append((SavedGroup(profile, title, opened, len(chips)), element))
        return chips

    def delete_saved_group(
        self, hwnd: int, profile: str, title: str, *, timeout_seconds: float = 3.0
    ) -> SavedDeleteOutcome:
        """Delete the rightmost closed saved group titled `title` from the window's bar.

        Refuses, touching nothing, unless the bar still shows another saved copy of the
        title, so the last copy of a group is never deleted. Opens the chip's menu with
        `ShowContextMenu` (never Invoke: that reopens a closed group), records the tabs it
        lists, and picks Delete group; a confirmation, if Chrome asks, is pressed once it
        has settled.
        """
        import win32con
        import win32process

        started = time.perf_counter()
        tabs: tuple[str, ...] = ()

        def outcome(deleted: bool, detail: str) -> SavedDeleteOutcome:
            return SavedDeleteOutcome(deleted=deleted, detail=detail, tabs=tabs, seconds=time.perf_counter() - started)

        def copies() -> list[tuple[SavedGroup, Any]]:
            return [(group, chip) for group, chip in self._saved_chips(hwnd, profile) if group.title == title]

        before = copies()
        closed = [chip for group, chip in before if not group.opened]
        if not closed:
            return outcome(False, f"no closed saved group called {title!r} on the bar")
        if len(before) < 2:
            return outcome(False, f"the only saved copy of {title!r}; kept")
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if not self._menus_closed(pid, timeout_seconds):
            return outcome(False, "a menu from the previous step is still open")

        closed[-1].QueryInterface(self._u.IUIAutomationElement3).ShowContextMenu()
        found = _poll(lambda: self._menu_item(pid, lambda name: name == "delete group"), timeout_seconds)
        items = [
            cast(str, item.CurrentName or "").strip()
            for item in self._popup_elements(pid, self._u.UIA_MenuItemControlTypeId)
        ]
        lowered = [item.lower() for item in items]
        if _TABS_IN_GROUP_ITEM in lowered:
            tabs = tuple(item for item in items[lowered.index(_TABS_IN_GROUP_ITEM) + 1 :] if item)
        if found is None or "open group" not in lowered:
            _press(win32con.VK_ESCAPE)
            return outcome(False, "the chip's menu did not offer Delete group")
        self._invoke(found[0])

        # As with ungrouping, a confirm is pressed only once its dialog has settled.
        seen_at: float | None = None
        pressed_at = 0.0

        def gone() -> bool | None:
            nonlocal seen_at, pressed_at
            if len(copies()) < len(before):
                return True
            confirm = self._confirm_button(hwnd, {"delete group", "delete"})
            if confirm is None:
                return None
            now = time.perf_counter()
            seen_at = now if seen_at is None else seen_at
            if now - seen_at >= _DIALOG_SETTLE_SECONDS and now - pressed_at >= _DIALOG_SETTLE_SECONDS:
                pressed_at = now
                with suppress(Exception):
                    self._invoke(confirm)
            return None

        if _poll(gone, _SAVED_DELETE_SECONDS) is None:
            if self._popup_elements(pid, self._u.UIA_MenuItemControlTypeId):
                _press(win32con.VK_ESCAPE)
            return outcome(False, f"saved group {title!r} is still on the bar")
        return outcome(True, "deleted")

    def _confirm_button(self, hwnd: int, names: set[str]) -> Any | None:
        """A button named one of `names` (lower-cased) in a dialog over the window, which Chrome
        hosts in the window's own tree or in a child HWND of it."""
        import win32gui

        hosts: list[int] = [hwnd]
        win32gui.EnumChildWindows(hwnd, lambda child, _: hosts.append(child) or True, 0)
        dialogs = self._uia.CreatePropertyCondition(self._u.UIA_ControlTypePropertyId, self._u.UIA_WindowControlTypeId)
        buttons = self._uia.CreatePropertyCondition(self._u.UIA_ControlTypePropertyId, self._u.UIA_ButtonControlTypeId)
        for host in hosts:
            try:
                dialog = self._uia.ElementFromHandle(host).FindFirst(self._u.TreeScope_Descendants, dialogs)
            except Exception:
                continue
            if not dialog:
                continue
            found = dialog.FindAll(self._u.TreeScope_Descendants, buttons)
            for index in range(found.Length):
                button = found.GetElement(index)
                if cast(str, button.CurrentName or "").strip().lower() in names:
                    return button
        return None

    # --- grouping (mouse and keyboard; foreground only) -------------------------------------------

    @contextmanager
    def foreground(self, hwnd: int, *, timeout_seconds: float = 2.0) -> Generator[bool]:
        """Bring a window to the front for the duration, then put the cursor, the previous
        foreground window and a minimised window's state back. Yields whether it got there."""
        import pywintypes
        import win32api
        import win32con
        import win32gui

        try:
            cursor = win32api.GetCursorPos()
        except pywintypes.error:
            # The lock screen holds the input desktop: no window can come forward.
            yield False
            return
        previous = win32gui.GetForegroundWindow()
        was_minimised = bool(win32gui.IsIconic(hwnd))
        try:
            # A process may only take the foreground right after input; a bare Alt tap counts.
            _press(win32con.VK_MENU)
            if was_minimised:
                win32gui.ShowWindow(hwnd, win32con.SW_RESTORE)
            arrived = _take_foreground(hwnd, timeout_seconds)
            if arrived:
                time.sleep(0.2)  # let a restored window lay out its tab strip before anything clicks it
            yield bool(arrived)
        finally:
            win32api.SetCursorPos(cursor)
            if was_minimised:
                win32gui.ShowWindow(hwnd, win32con.SW_MINIMIZE)
            if previous and previous != hwnd and win32gui.IsWindow(previous):
                with suppress(Exception):
                    win32gui.SetForegroundWindow(previous)

    def group_tab(
        self,
        tab: ChromeTab,
        *,
        title: str,
        new: bool,
        home_hwnd: int | None = None,
        timeout_seconds: float = 3.0,
    ) -> GroupOutcome:
        """Put an ungrouped tab into a new group called `title`, or into the profile's existing one.

        The menu lists every group in the profile, and joining one in another window
        (`home_hwnd`) moves the tab there; the tab then has a new RuntimeId, so arrival
        is checked by a tab with its title turning up in the home window's group.

        Chrome offers grouping only on the tab's context menu, and that menu opens only for a
        real right-click on a foreground window, so this moves the mouse. Run it inside
        `foreground(tab.window_hwnd)`. Refuses, touching nothing, when the tab has gone, its
        title changed, it is already grouped, or a click would not land on it; once a menu is
        open, any surprise closes it with Escape.
        """
        import win32api
        import win32con
        import win32process

        started = time.perf_counter()

        def outcome(grouped: bool, detail: str) -> GroupOutcome:
            return GroupOutcome(grouped=grouped, detail=detail, seconds=time.perf_counter() - started)

        element = self.find_tab_element(tab)
        if element is None:
            return outcome(False, "tab no longer present")
        current_title = parse_tab_name(cast(str, element.CurrentName or "")).title
        if current_title != tab.title:
            return outcome(False, f"title changed to {current_title!r}")
        if self._group_of(element) is not None:
            return outcome(False, "tab is already in a group")
        if not _bring_forward(tab.window_hwnd):
            return outcome(False, "window is not in the foreground")

        _, pid = win32process.GetWindowThreadProcessId(tab.window_hwnd)
        home = home_hwnd if home_hwnd is not None and home_hwnd != tab.window_hwnd else None
        before = self._titled_in_group(home, title, tab.title) if home is not None else 0
        # A right-click made while the previous step's menu is still closing is swallowed.
        if not self._menus_closed(pid, timeout_seconds):
            return outcome(False, "a menu from the previous step is still open")

        scroll = element.GetCurrentPattern(self._u.UIA_ScrollItemPatternId)
        if bool(scroll):
            scroll.QueryInterface(self._u.IUIAutomationScrollItemPattern).ScrollIntoView()
        rect = element.CurrentBoundingRectangle
        x, y = (rect.left + rect.right) // 2, (rect.top + rect.bottom) // 2
        if rect.right <= rect.left or rect.bottom <= rect.top or not self._is_at_point(tab, element, x, y):
            return outcome(False, "tab is not visible where a click would land")

        win32api.SetCursorPos((x, y))
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTDOWN, 0, 0)
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTUP, 0, 0)
        found = _poll(lambda: self._menu_item(pid, _is_group_entry), timeout_seconds)
        if found is None:
            _press(win32con.VK_ESCAPE)
            return outcome(False, "context menu did not offer a group entry")
        entry, entry_name = found
        if entry_name == "add tab to new group":
            # Chrome offers this flat entry only while the window has no groups at all.
            if not new:
                _press(win32con.VK_ESCAPE)
                return outcome(False, f"group {title!r} no longer exists")
            self._invoke(entry)
        else:
            expand = entry.GetCurrentPattern(self._u.UIA_ExpandCollapsePatternId)
            if not bool(expand):
                _press(win32con.VK_ESCAPE)
                return outcome(False, f"unexpected menu entry {entry_name!r}")
            expand.QueryInterface(self._u.IUIAutomationExpandCollapsePattern).Expand()
            wanted = "new group" if new else title.lower()
            chosen = _poll(lambda: self._menu_items(pid, lambda name: name == wanted) or None, timeout_seconds)
            if chosen is None or len(chosen) > 1:
                _press(win32con.VK_ESCAPE)
                _press(win32con.VK_ESCAPE)
                if chosen is not None:
                    return outcome(False, f"{len(chosen)} menu entries named {title!r}; cannot tell them apart")
                return outcome(False, "new-group entry not offered" if new else f"group {title!r} not offered")
            self._invoke(chosen[0])

        if new:
            field = _poll(lambda: self._title_field(pid), timeout_seconds)
            if field is None:
                return outcome(False, "group created but its title field did not appear; left unnamed")
            if not field.CurrentHasKeyboardFocus or not _foreground_is(pid):
                _press(win32con.VK_ESCAPE)
                return outcome(False, "group created but its title field lost focus; left unnamed")
            _type_text(title)
            _press(win32con.VK_RETURN)

        if home is not None:
            arrived = _poll(
                lambda: True if self._titled_in_group(home, title, tab.title) > before else None, timeout_seconds
            )
            if arrived is None:
                return outcome(False, f"tab did not show up in group {title!r} in its home window")
            return outcome(True, "moved")
        joined = _poll(lambda: self._joined(tab, title), timeout_seconds)
        if joined is None:
            return outcome(False, f"tab did not show up in group {title!r}")
        return outcome(True, "created" if new else "joined")

    def move_to_window(
        self, tab: ChromeTab, target_hwnd: int, *, timeout_seconds: float = 3.0
    ) -> tuple[GroupOutcome, ChromeTab | None]:
        """Move an ungrouped tab into another window through "Move tab to another window".

        That submenu names each window after its active tab (`<title> and N other tabs`,
        long titles cut short with `…`), so the entry must match the target's active tab
        and tab count and be the only one that does. Returns the tab as it now sits in the
        target window, with its new RuntimeId. Run it inside `foreground(tab.window_hwnd)`.
        """
        import win32api
        import win32con
        import win32process

        started = time.perf_counter()

        def outcome(done: bool, detail: str) -> GroupOutcome:
            return GroupOutcome(grouped=done, detail=detail, seconds=time.perf_counter() - started)

        element = self.find_tab_element(tab)
        if element is None:
            return outcome(False, "tab no longer present"), None
        current_title = parse_tab_name(cast(str, element.CurrentName or "")).title
        if current_title != tab.title:
            return outcome(False, f"title changed to {current_title!r}"), None
        if self._group_of(element) is not None:
            return outcome(False, "tab is already in a group"), None
        target = self.read_window(target_hwnd)
        active = next((each for each in target.tabs if each.selected), None) if target is not None else None
        if target is None or active is None:
            return outcome(False, "target window has gone or has no active tab"), None
        if not _bring_forward(tab.window_hwnd):
            return outcome(False, "window is not in the foreground"), None

        _, pid = win32process.GetWindowThreadProcessId(tab.window_hwnd)
        before = {each.runtime_id for each in target.tabs}
        if not self._menus_closed(pid, timeout_seconds):
            return outcome(False, "a menu from the previous step is still open"), None
        scroll = element.GetCurrentPattern(self._u.UIA_ScrollItemPatternId)
        if bool(scroll):
            scroll.QueryInterface(self._u.IUIAutomationScrollItemPattern).ScrollIntoView()
        rect = element.CurrentBoundingRectangle
        x, y = (rect.left + rect.right) // 2, (rect.top + rect.bottom) // 2
        if rect.right <= rect.left or rect.bottom <= rect.top or not self._is_at_point(tab, element, x, y):
            return outcome(False, "tab is not visible where a click would land"), None

        win32api.SetCursorPos((x, y))
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTDOWN, 0, 0)
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTUP, 0, 0)
        found = _poll(lambda: self._menu_item(pid, lambda name: name == "move tab to another window"), timeout_seconds)
        if found is None:
            _press(win32con.VK_ESCAPE)
            return outcome(False, "context menu did not offer Move tab to another window"), None
        expand = found[0].GetCurrentPattern(self._u.UIA_ExpandCollapsePatternId)
        if not bool(expand):
            _press(win32con.VK_ESCAPE)
            return outcome(False, "Move tab to another window did not open a submenu"), None
        expand.QueryInterface(self._u.IUIAutomationExpandCollapsePattern).Expand()
        chosen = _poll(
            lambda: self._menu_items(pid, lambda name: names_window(name, active.title, len(target.tabs))) or None,
            timeout_seconds,
        )
        if chosen is None or len(chosen) > 1:
            _press(win32con.VK_ESCAPE)
            _press(win32con.VK_ESCAPE)
            if chosen is not None:
                return outcome(False, f"{len(chosen)} windows are named like the target; cannot tell them apart"), None
            return outcome(False, "target window not offered"), None
        self._invoke(chosen[0])

        def arrived() -> ChromeTab | None:
            window = self.read_window(target_hwnd)
            if window is None:
                return None
            fresh = [each for each in window.tabs if each.runtime_id not in before and each.title == tab.title]
            return fresh[0] if len(fresh) == 1 and fresh[0].group is None else None

        moved = _poll(arrived, timeout_seconds)
        if moved is None:
            return outcome(False, "tab did not show up in the target window"), None
        return outcome(True, "moved"), moved

    def ungroup(self, tab: ChromeTab, *, title: str, timeout_seconds: float = 3.0) -> GroupOutcome:
        """Dissolve the group `tab` sits in, through the editor bubble its header opens on a
        right-click; its tabs stay put.

        A saved group asks first ("Ungroup tab group?", in a dialog inside the window),
        because ungrouping deletes it from the saved groups too; that is confirmed here.

        Run it inside `foreground(tab.window_hwnd)`. Refuses, touching nothing, when the tab
        has gone or its group is no longer called `title`.
        """
        import win32api
        import win32con
        import win32process

        started = time.perf_counter()

        def outcome(done: bool, detail: str) -> GroupOutcome:
            return GroupOutcome(grouped=done, detail=detail, seconds=time.perf_counter() - started)

        element = self.find_tab_element(tab)
        group = self._group_of(element) if element is not None else None
        if element is None or group is None or group.title != title:
            return outcome(False, f"tab is no longer in a group called {title!r}")
        if not _bring_forward(tab.window_hwnd):
            return outcome(False, "window is not in the foreground")
        header = self._group_header(element)
        if header is None:
            return outcome(False, "group header not found")
        _, pid = win32process.GetWindowThreadProcessId(tab.window_hwnd)
        if not self._menus_closed(pid, timeout_seconds):
            return outcome(False, "a menu from the previous step is still open")
        rect = header.CurrentBoundingRectangle
        x, y = (rect.left + rect.right) // 2, (rect.top + rect.bottom) // 2
        if rect.right <= rect.left or rect.bottom <= rect.top or not self._is_at_point(tab, header, x, y):
            return outcome(False, "group header is not visible where a click would land")
        win32api.SetCursorPos((x, y))
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTDOWN, 0, 0)
        win32api.mouse_event(win32con.MOUSEEVENTF_RIGHTUP, 0, 0)
        found = _poll(lambda: self._bubble_button(pid, "ungroup"), timeout_seconds)
        if found is None:
            _press(win32con.VK_ESCAPE)
            return outcome(False, "group editor did not offer Ungroup")
        self._invoke(found)

        # Chrome ignores a dialog's buttons for a moment after it appears, and treats
        # presses closer together than a double-click as accidental, so the confirm is
        # pressed only once the dialog has settled, and retried no faster than that.
        seen_at: float | None = None
        pressed_at = 0.0

        def settled() -> bool | None:
            nonlocal seen_at, pressed_at
            if self._group_of_tab(tab) is None:
                return True
            confirm = self._dialog_button(tab.window_hwnd, _UNGROUP_DIALOG_TITLE, "ungroup")
            now = time.perf_counter()
            if confirm is None:
                return None
            seen_at = now if seen_at is None else seen_at
            if now - seen_at >= _DIALOG_SETTLE_SECONDS and now - pressed_at >= _DIALOG_SETTLE_SECONDS:
                pressed_at = now
                with suppress(Exception):
                    self._invoke(confirm)
            return None

        gone = _poll(settled, timeout_seconds + 2 * _DIALOG_SETTLE_SECONDS)
        if gone is None:
            return outcome(False, f"group {title!r} is still there")
        return outcome(True, "ungrouped")

    def _group_header(self, element: Any) -> Any | None:
        raw = self._uia.RawViewWalker
        parent = raw.GetParentElement(element)
        if not parent or parent.CurrentClassName != _GROUP_VIEW_CLASS:
            return None
        child = raw.GetFirstChildElement(parent)
        while child:
            if child.CurrentClassName == _GROUP_HEADER_CLASS:
                return child
            child = raw.GetNextSiblingElement(child)
        return None

    def _group_of_tab(self, tab: ChromeTab) -> TabGroup | None:
        element = self.find_tab_element(tab)
        return self._group_of(element) if element is not None else None

    def _titled_in_group(self, hwnd: int, group_title: str, tab_title: str) -> int:
        """How many tabs titled `tab_title` sit in the window's group called `group_title`."""
        window = self.read_window(hwnd)
        if window is None:
            return 0
        return sum(
            1
            for tab in window.tabs
            if tab.title == tab_title and tab.group is not None and tab.group.title == group_title
        )

    def _joined(self, tab: ChromeTab, title: str) -> bool | None:
        element = self.find_tab_element(tab)
        group = self._group_of(element) if element is not None else None
        return True if group is not None and group.title == title else None

    def _is_at_point(self, tab: ChromeTab, element: Any, x: int, y: int) -> bool:
        """Whether a click at (x, y) reaches this tab: the point is in the tab's own window, not
        another window over it, and the tab sits inside the strip's visible area.

        UIA hit-testing cannot say this directly: over a vertical strip it returns a
        `ShadowFrameView` overlay rather than the tab underneath.
        """
        import win32con
        import win32gui

        try:
            under = win32gui.WindowFromPoint((x, y))
        except Exception:
            return False
        if not under or win32gui.GetAncestor(under, win32con.GA_ROOT) != tab.window_hwnd:
            return False
        strip = self._find_tab_strip(tab.window_hwnd, self._uia.ElementFromHandle(tab.window_hwnd))
        if strip is None:
            return False
        area = strip.CurrentBoundingRectangle
        inside = area.left <= x < area.right and area.top <= y < area.bottom
        return inside and not element.CurrentIsOffscreen

    def _popup_elements(self, pid: int, control_type: int) -> list[Any]:
        """Elements of one control type in the process's popups (menus, bubbles), not its browser windows."""
        import win32gui
        import win32process

        handles: list[int] = []

        def callback(hwnd: int, lparam: int) -> bool:
            del lparam
            ours = win32gui.IsWindowVisible(hwnd) and win32process.GetWindowThreadProcessId(hwnd)[1] == pid
            browser = win32gui.GetClassName(hwnd) == CHROME_WINDOW_CLASS and win32gui.GetWindowText(hwnd).strip()
            if ours and not browser:
                handles.append(hwnd)
            return True

        win32gui.EnumWindows(callback, 0)
        condition = self._uia.CreatePropertyCondition(self._u.UIA_ControlTypePropertyId, control_type)
        found: list[Any] = []
        for hwnd in handles:
            try:
                matches = self._uia.ElementFromHandle(hwnd).FindAll(self._u.TreeScope_Subtree, condition)
            except Exception:
                continue
            found.extend(matches.GetElement(i) for i in range(matches.Length))
        return found

    def _menu_item(self, pid: int, matches: Callable[[str], bool]) -> tuple[Any, str] | None:
        """The first open menu item whose lower-cased name matches, with that name."""
        for item in self._popup_elements(pid, self._u.UIA_MenuItemControlTypeId):
            name = cast(str, item.CurrentName or "").strip().lower()
            if name and matches(name):
                return item, name
        return None

    def _menu_items(self, pid: int, matches: Callable[[str], bool]) -> list[Any]:
        """Every open menu item whose lower-cased name matches."""
        return [
            item
            for item in self._popup_elements(pid, self._u.UIA_MenuItemControlTypeId)
            if matches(cast(str, item.CurrentName or "").strip().lower())
        ]

    def _bubble_button(self, pid: int, name: str) -> Any | None:
        """The open bubble's menu button named exactly `name` (lower-cased), as in the group editor.

        An exact name, because the same bubble offers Delete group and Close group."""
        for button in self._popup_elements(pid, self._u.UIA_ButtonControlTypeId):
            if (
                cast(str, button.CurrentClassName or "") == _BUBBLE_BUTTON_CLASS
                and cast(str, button.CurrentName or "").strip().lower() == name
            ):
                return button
        return None

    def _dialog_button(self, hwnd: int, dialog_title: str, name: str) -> Any | None:
        """The button named exactly `name` (lower-cased) in the window's dialog titled `dialog_title`."""
        condition = self._uia.CreatePropertyCondition(self._u.UIA_NamePropertyId, dialog_title)
        try:
            dialog = self._uia.ElementFromHandle(hwnd).FindFirst(self._u.TreeScope_Descendants, condition)
        except Exception:
            return None
        if not dialog:
            return None
        buttons = dialog.FindAll(
            self._u.TreeScope_Descendants,
            self._uia.CreatePropertyCondition(self._u.UIA_ControlTypePropertyId, self._u.UIA_ButtonControlTypeId),
        )
        for index in range(buttons.Length):
            button = buttons.GetElement(index)
            if cast(str, button.CurrentName or "").strip().lower() == name:
                return button
        return None

    def _menus_closed(self, pid: int, timeout_seconds: float) -> bool:
        """Wait until the process shows no menu, as after a pick or an Escape."""
        return bool(
            _poll(
                lambda: True if not self._popup_elements(pid, self._u.UIA_MenuItemControlTypeId) else None,
                timeout_seconds,
            )
        )

    def _title_field(self, pid: int) -> Any | None:
        for field in self._popup_elements(pid, self._u.UIA_EditControlTypeId):
            if _TITLE_FIELD_CLASS_HINT in cast(str, field.CurrentClassName or ""):
                return field
        return None

    def _invoke(self, element: Any) -> None:
        element.GetCurrentPattern(self._u.UIA_InvokePatternId).QueryInterface(
            self._u.IUIAutomationInvokePattern
        ).Invoke()


def _window_rect(hwnd: int) -> tuple[int, int, int, int] | None:
    """The window's rect, or its restored rect while minimised (a minimised window sits at -32000)."""
    import win32gui

    try:
        left, top, right, bottom = (
            win32gui.GetWindowPlacement(hwnd)[4] if win32gui.IsIconic(hwnd) else win32gui.GetWindowRect(hwnd)
        )
        return (left, top, right, bottom)
    except Exception:
        return None


def _monitor_origin(hwnd: int) -> tuple[int, int] | None:
    import win32api
    import win32con

    try:
        info = win32api.GetMonitorInfo(win32api.MonitorFromWindow(hwnd, win32con.MONITOR_DEFAULTTONEAREST))
        left, top = info["Monitor"][:2]
        return (left, top)
    except Exception:
        return None


def chrome_window_handles() -> list[int]:
    """Top-level Chrome browser-process windows with a title, on every virtual desktop."""
    import win32gui
    import win32process

    from desktop_manager.win32 import get_process_details

    handles: list[int] = []
    pid_names: dict[int, str | None] = {}

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if win32gui.GetClassName(hwnd) != CHROME_WINDOW_CLASS or not win32gui.GetWindowText(hwnd).strip():
            return True
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid not in pid_names:
            pid_names[pid] = get_process_details(pid)[0]
        if (pid_names[pid] or "").lower() == CHROME_PROCESS_NAME:
            handles.append(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return handles


def window_profile(hwnd: int) -> tuple[str | None, str | None]:
    """(profile directory, profile display name) from the window's shell relaunch properties."""
    try:
        from win32com.propsys import propsys, pscon

        store = propsys.SHGetPropertyStoreForWindow(hwnd, propsys.IID_IPropertyStore)
        command = store.GetValue(pscon.PKEY_AppUserModel_RelaunchCommand).GetValue()
        display = store.GetValue(pscon.PKEY_AppUserModel_RelaunchDisplayNameResource).GetValue()
    except Exception:
        return None, None
    return (
        profile_dir_from_relaunch_command(cast("str | None", command)),
        profile_name_from_relaunch_display_name(cast("str | None", display)),
    )


def names_window(entry: str, active_title: str, tab_count: int) -> bool:
    """Whether a "Move tab to another window" entry (lower-cased) names the window whose
    active tab is `active_title` and which holds `tab_count` tabs."""
    others = tab_count - 1
    suffix = "" if others == 0 else f" and {others} other tab{'' if others == 1 else 's'}"
    if suffix and not entry.endswith(suffix):
        return False
    head = entry[: len(entry) - len(suffix)] if suffix else entry
    title = active_title.strip().lower()
    if head.endswith("…"):
        return len(head) > 1 and title.startswith(head[:-1])
    return head == title


def _is_group_entry(name: str) -> bool:
    """ "Add tab to new group" (a window with no groups) or the "Add tab to group" submenu -
    not "Add tab to new split view", which sits right above them."""
    return name in {"add tab to new group", "add tab to group"}


def _foreground_is(pid: int) -> bool:
    import win32gui
    import win32process

    return win32process.GetWindowThreadProcessId(win32gui.GetForegroundWindow())[1] == pid


def _bring_forward(hwnd: int, timeout_seconds: float = 1.0) -> bool:
    """Put the window back in front if something took the foreground, such as Chrome
    activating the window a tab was just moved into."""
    import win32con
    import win32gui

    if win32gui.GetForegroundWindow() == hwnd:
        return True
    _press(win32con.VK_MENU)
    if not _take_foreground(hwnd, timeout_seconds):
        return False
    time.sleep(0.2)
    return True


def _take_foreground(hwnd: int, timeout_seconds: float) -> bool:
    """Ask for the foreground, and ask again half way through: a window just moved in
    from another virtual desktop can refuse the first request."""
    import win32con
    import win32gui

    def arrived() -> bool | None:
        return True if win32gui.GetForegroundWindow() == hwnd else None

    for attempt in range(2):
        if attempt:
            _press(win32con.VK_MENU)
        with suppress(Exception):
            win32gui.SetForegroundWindow(hwnd)
        if _poll(arrived, timeout_seconds / 2):
            return True
    return False


def _press(virtual_key: int) -> None:
    import win32api
    import win32con

    win32api.keybd_event(virtual_key, 0, 0, 0)
    win32api.keybd_event(virtual_key, 0, win32con.KEYEVENTF_KEYUP, 0)


class _KeyboardInput(ctypes.Structure):
    _fields_ = (
        ("wVk", ctypes.c_ushort),
        ("wScan", ctypes.c_ushort),
        ("dwFlags", ctypes.c_ulong),
        ("time", ctypes.c_ulong),
        ("dwExtraInfo", ctypes.c_size_t),
    )


class _InputUnion(ctypes.Union):
    # As large as the biggest real member (MOUSEINPUT), or SendInput rejects the struct size.
    _fields_ = (("ki", _KeyboardInput), ("padding", ctypes.c_byte * 32))


class _Input(ctypes.Structure):
    _fields_ = (("type", ctypes.c_ulong), ("union", _InputUnion))


_INPUT_KEYBOARD = 1
_KEYEVENTF_KEYUP = 0x0002
_KEYEVENTF_UNICODE = 0x0004


def _type_text(text: str) -> None:
    """Type text into whatever has focus as Unicode key events, independent of keyboard layout.

    UIA's ValuePattern.SetValue on the group title field shows the text but
    Chrome never commits it, so the title has to arrive as typing.
    """
    data = text.encode("utf-16-le")
    events = [
        _Input(
            _INPUT_KEYBOARD, _InputUnion(ki=_KeyboardInput(0, int.from_bytes(data[i : i + 2], "little"), flags, 0, 0))
        )
        for i in range(0, len(data), 2)
        for flags in (_KEYEVENTF_UNICODE, _KEYEVENTF_UNICODE | _KEYEVENTF_KEYUP)
    ]
    array = (_Input * len(events))(*events)
    ctypes.windll.user32.SendInput(len(events), array, ctypes.sizeof(_Input))


def _poll[T](probe: Callable[[], T | None], timeout_seconds: float) -> T | None:
    deadline = time.perf_counter() + timeout_seconds
    while True:
        result = probe()
        if result is not None:
            return result
        if time.perf_counter() >= deadline:
            return None
        time.sleep(_POLL_SECONDS)
