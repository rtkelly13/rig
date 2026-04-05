---
name: visual-explainer
description: Transform complex project workflows, architectural patterns, and data states into polished, interactive HTML visualizations. Use when explaining systems, visualizing data flow, or creating architectural diagrams for documentation.
---

# Skill: Visual Explainer

This skill allows agents to transform complex project workflows, architectural patterns, and data states into polished, interactive HTML visualizations.

## Guidelines for Agents

When explaining a complex process (e.g., the Ingestion Pipeline) or a system architecture:

1. **Prefer Visuals**: Instead of long ASCII diagrams or nested lists, generate a self-contained HTML file in `docs/visuals/`.
1. **Standard Stack**:
   - **Mermaid.js**: For flowcharts, sequence diagrams, and state machines.
   - **Tailwind CSS (CDN)**: For modern, responsive layouts.
   - **Inter Font**: For clean, professional typography.
1. **Naming Convention**: `docs/visuals/<process-name>.html`
1. **Trigger**: Use this skill when the user asks to "visualize", "explain", or "diagram" a part of the system.

## Command Reference

- `/generate-visual-workflow`: Generates an interactive Mermaid flowchart.
- `/generate-architectural-map`: Generates a themed layout of system components.

## Implementation Pattern

```html
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>Visual Explanation</title>
    <script src="https://cdn.jsdelivr.net/npm/mermaid@10/dist/mermaid.min.js"></script>
    <script src="https://cdn.tailwindcss.com"></script>
    <link href="https://fonts.googleapis.com/css2?family=Inter:wght@400;600;700&display=swap" rel="stylesheet">
    <style>
        body { font-family: 'Inter', sans-serif; }
        .mermaid { background: #f9fafb; border-radius: 0.5rem; padding: 1rem; }
    </style>
</head>
<body class="bg-gray-50 text-gray-900 p-8">
    <div class="max-w-5xl mx-auto">
        <header class="mb-8">
            <h1 class="text-3xl font-bold text-indigo-600">TITLE</h1>
            <p class="text-gray-600 mt-2">DESCRIPTION</p>
        </header>
        
        <div class="mermaid">
            MERMAID_DIAGRAM_CODE
        </div>
    </div>
    <script>mermaid.initialize({ startOnLoad: true, theme: 'neutral' });</script>
</body>
</html>
```
