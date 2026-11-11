#!/bin/bash
# Wait for the Codex quota window, then hand VTR's UI to GPT at ultra reasoning.
cd /root/workspace/vtr || exit 1
PROMPT="Read docs/GPT-UI-BRIEF.md first. Then read the assets it lists (design doc, feature matrix, API surface, UI sketches in UI-Dev/*.png, and the Services/ code). Design and implement a complete, closed-loop WinForms GUI for VTR. You have full design freedom; the brief states the product facts, constraints and what to avoid. Keep Services/ and the server unchanged. Publish win-x64, render every main screen with --render, and write docs/GPT-UI-NOTES.md. Do not commit."

for i in $(seq 1 24); do
  echo "=== attempt $i at $(date '+%F %T')" >> /tmp/codex-gptui.log
  printf '' | timeout 7200 codex exec -m gpt-6-astra -c model_reasoning_effort=ultra \
    --sandbox workspace-write "$PROMPT" >> /tmp/codex-gptui.log 2>&1
  rc=$?
  if grep -q "You.ve hit your usage limit" /tmp/codex-gptui.log; then
    echo "quota window closed (rc=$rc); retry in 5 min" >> /tmp/codex-gptui.log
    sleep 300
    continue
  fi
  echo "finished rc=$rc at $(date '+%F %T')" >> /tmp/codex-gptui.log
  break
done
