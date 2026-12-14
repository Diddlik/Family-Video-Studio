# Local Markdown issue tracker

Use one `.scratch/<feature>/` directory per feature. Store the spec in `spec.md` and each ticket in `issues/<NN>-<slug>.md`, starting at `01`. Link to tickets by their paths.

Record triage in a `Status:` line near the top. Record dependencies in a `Blocked by:` line. Append discussion under `## Comments`. To close a completed implementation ticket, set `Status: resolved` and record the result.

For `/wayfinder`, keep `map.md` with `## Notes`, `## Decisions so far` and `## Fog`. Add a `Type:` line to each child ticket (`research`, `prototype`, `grilling` or `task`). Pick the lowest-numbered open, unclaimed ticket whose dependencies are resolved. Set `Status: claimed` before starting. On completion, add `## Answer`, set `Status: resolved`, and link to the answer from `## Decisions so far`.
