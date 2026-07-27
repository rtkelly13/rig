import json
import pathlib
import sys


def generate_comment(json_path: str = "coverage.json", output_path: str = "coverage_summary.md"):
    p = pathlib.Path(json_path)
    if not p.exists():
        sys.stderr.write(f"Coverage JSON {json_path} not found.\n")
        sys.exit(0)

    data = json.loads(p.read_text(encoding="utf-8"))
    totals = data.get("totals", {})
    total_pct = totals.get("percent_covered", 0.0)

    lines = [
        "## 📊 Code Coverage Analysis Report",
        "",
        f"**Overall Code Coverage:** `{total_pct:.1f}%`",
        "",
        "| Module / File | Executed Lines | Missing Lines | Coverage % |",
        "| :--- | :--- | :--- | :--- |",
    ]

    files = data.get("files", {})
    sorted_files = sorted(files.items(), key=lambda item: item[1].get("summary", {}).get("percent_covered", 0))

    for filepath, fdata in sorted_files:
        summary = fdata.get("summary", {})
        covered = summary.get("covered_lines", 0)
        num_statements = summary.get("num_statements", 0)
        pct = summary.get("percent_covered", 0.0)
        missing = fdata.get("missing_lines", [])

        missing_str = ", ".join(str(m) for m in missing[:5])
        if len(missing) > 5:
            missing_str += f" (+{len(missing) - 5} more)"
        if not missing_str:
            missing_str = "None 🎉"

        rel_path = filepath
        if "src/" in filepath:
            rel_path = filepath[filepath.find("src/") :]

        lines.append(f"| `{rel_path}` | `{covered}/{num_statements}` | `{missing_str}` | `{pct:.1f}%` |")

    lines.append("")
    lines.append("> *Generated automatically by GitHub Actions CI via `shared-utilities` governance toolkit.*")

    pathlib.Path(output_path).write_text("\n".join(lines), encoding="utf-8")
    sys.stderr.write(f"Coverage markdown comment written to {output_path}\n")


if __name__ == "__main__":
    json_arg = sys.argv[1] if len(sys.argv) > 1 else "coverage.json"
    out_arg = sys.argv[2] if len(sys.argv) > 2 else "coverage_summary.md"
    generate_comment(json_arg, out_arg)
