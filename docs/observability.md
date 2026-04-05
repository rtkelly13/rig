# Observability

shared-utilities uses OpenTelemetry to capture traces and logs from CLI invocations. Tracing is **always on** but near-zero cost: spans and log records are buffered in memory and flushed to NDJSON files on process exit. No collector, dashboard, or external service is required.

## Two Signals

| Signal     | Output path                            | Format                       |
| ---------- | -------------------------------------- | ---------------------------- |
| **Traces** | `.logs/traces/<YYYY-MM-DD>.ndjson`     | OTel `resourceSpans` envelope |
| **Logs**   | `.logs/logs/<YYYY-MM-DD>.ndjson`       | OTel `resourceLogs` envelope  |

Both are initialised by `init_tracing()` at CLI startup. The `.logs/` directory is created on first run and is git-ignored.

## Architecture

```
CLI startup
    |
    v
init_tracing()
    |
    +-> TracerProvider + SimpleSpanProcessor
    |     -> JsonlFileExporter  -> .logs/traces/<date>.ndjson
    |
    +-> LoggerProvider + SimpleLogRecordProcessor
          -> JsonlLogFileExporter  -> .logs/logs/<date>.ndjson
```

Every CLI subcommand is wrapped in a root span. Child spans created with `@traced` or `get_tracer()` nest under it automatically.

## Instrumenting Code

### `@traced` decorator (most common)

```python
from desktop_manager.tracing import traced

@traced("workspace.apply-layout")
def apply_layout(config):
    ...  # exceptions auto-recorded as span ERROR with error.type + error.message
```

### Manual spans with `get_tracer`

```python
from desktop_manager.tracing import get_tracer

tracer = get_tracer("desktop_manager.workspace")

def move_window(hwnd, desktop):
    with tracer.start_as_current_span("move-window") as span:
        span.set_attribute("window.hwnd", hwnd)
        ...
```

### Thread pool context propagation

```python
from desktop_manager.tracing import propagate_context
from concurrent.futures import ThreadPoolExecutor

with ThreadPoolExecutor() as pool:
    futures = {
        pool.submit(propagate_context(do_work), item): item
        for item in items
    }
```

### Structured logging

```python
from desktop_manager.tracing import get_logger

log = get_logger("my_module")
log.info("Applying workspace", extra={"workspace": "dev"})
# -> OTel log record with attribute workspace="dev"
# -> Written to .logs/logs/<date>.ndjson
```

## Design Decisions

1. **File-only, no collector.** This is a personal CLI tool. Traces write to local NDJSON files queryable with DuckDB or `jq`. There is no OTLP exporter or collector dependency.

2. **No metrics (yet).** Counters for command invocations and histograms for duration can be added later if there is a consumer for them.

## Querying Traces (DuckDB)

The NDJSON files use the standard OTel envelope format (`resourceSpans -> scopeSpans -> spans`). DuckDB can query them directly:

```python
import duckdb

con = duckdb.connect()
con.execute("""
    SELECT
        sp.name,
        sp.traceId,
        (CAST(sp.endTimeUnixNano AS BIGINT) - CAST(sp.startTimeUnixNano AS BIGINT)) / 1e6 AS duration_ms,
        sp.status.code AS status_code
    FROM read_json_auto('.logs/traces/*.ndjson'),
         UNNEST(resourceSpans) AS t(rs),
         UNNEST(rs.scopeSpans) AS t2(ss),
         UNNEST(ss.spans) AS t3(sp)
    ORDER BY sp.startTimeUnixNano DESC
    LIMIT 20
""").df()
```

## Reference Implementation

The tracing module in [`the-vault-system`](https://github.com/rtkelly13/the-vault-system) (`src/tvs/tracing.py`) provides the full OTel + structlog implementation this design is based on. Key components: `TracerProvider`, `LoggerProvider`, file exporters, `@traced` decorator, `start_command_span`, `propagate_context`, and `get_logger`.
