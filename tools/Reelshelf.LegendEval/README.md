# Reelshelf.LegendEval

Offline legend detection eval harness and scoped remote eval client. Runs the API's own `ILegendRecognizer` implementations directly against a cached local snapshot of labelled clips so prompts, reference-sheet layouts, HUD cropping, video proxies, and question criteria can be iterated in seconds without deploying to prod.

## Quick start

1. **Snapshot the labelled dataset** (once, or whenever baseline labels change):

   ```bash
   export REELSHELF_BASE_URL=https://reelshelf.app
   export REELSHELF_EVAL_TOKEN=... # matches LegendDetection:EvalApiToken (32+ chars)
   dotnet run --project tools/Reelshelf.LegendEval -- sync
   ```

   Or import a JSON file exported from `GET /api/legend-detection/eval-dataset` or `GET /api/legend-detection/clips`:

   ```bash
   dotnet run --project tools/Reelshelf.LegendEval -- sync --from-file clips.json
   ```

2. **Iterate rapidly on the stratified `quick` split (~80–100 clips from `dev`):**

   ```bash
   export GEMINI_API_KEY=...
   # The same 0.5 fps 480p keyframe proxy production sends inline (cached locally after the first run):
   dotnet run --project tools/Reelshelf.LegendEval -- run \
     --provider gemini-decisions-hybrid \
     --split quick \
     --video-mode proxy \
     --concurrency 8 \
     --max-cost-usd 0.50 \
     --note "baseline proxy"
   ```

3. **Inspect misses & experiment history:**
   - Every run appends a row to `.eval-cache/results.tsv`.
   - For `quick` and `dev`, missed clips' cropped HUD panels and `meta.json` (including `raw_response`) are written under `.eval-cache/runs/<run-id>/misses/<clip-id>/`.
   - For `quick` and `dev`, every clip's outcome (with `raw_response`) is also written to `.eval-cache/runs/<run-id>/outcomes.jsonl`, so decision thresholds and calibration can be studied offline without new API calls.
   - Re-check specific misses with `--clips <id-prefix,...>`; it only narrows within the chosen split.
   - Calls rejected with 429 (per-minute token quota) are retried after the wait the API asks for; latency counts only the attempt that succeeded.
   - `holdout` (~20% stratified split) withholds per-clip misses by default so iterative prompt/criteria tuning cannot overfit to it.

4. **Validate on `dev` / `holdout`, ship PR, and trigger a confirmatory remote eval:**
   ```bash
   dotnet run --project tools/Reelshelf.LegendEval -- run --provider gemini-decisions-hybrid --split holdout --video-mode proxy --note "holdout check"
   dotnet run --project tools/Reelshelf.LegendEval -- remote start --provider gemini-decisions-hybrid
   dotnet run --project tools/Reelshelf.LegendEval -- remote list
   ```
