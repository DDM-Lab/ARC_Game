#!/bin/bash
# Auton caps queued+running jobs per user (50). Put one sbatch command per line in
# $CORA_ROOT/icml/queue.txt; this submits lines while the cap allows and moves each submitted line to
# queue.done with its job id. Run it every few minutes (e.g. a loop on your laptop over ssh).
cd "${CORA_ROOT:-/zfsauton/scratch/$USER/CORA}/icml" || exit 1
touch queue.txt queue.done
while [ -s queue.txt ]; do
  line=$(head -1 queue.txt)
  out=$(bash -c "$line" 2>&1 | tail -1)
  if echo "$out" | grep -qE "^[0-9]+$"; then echo "$out $line" >> queue.done; sed -i 1d queue.txt; echo "submitted $out"
  else echo "held: $out"; break; fi
done
echo "left: $(wc -l < queue.txt)"
