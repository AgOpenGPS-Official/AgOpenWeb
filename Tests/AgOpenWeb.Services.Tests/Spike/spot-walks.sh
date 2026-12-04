#!/bin/bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. The spike's walks on one AWS spot instance:
# every set of fields with every planner, as a queue of small tasks worked by all the instance's threads.
#
#   spot-walks.sh run <out dir> [planners] [sets]     default: "today search search2", all five sets
#   spot-walks.sh down                                 terminate it
#
# Uses what Tools/harness-runner/spot-round.sh setup made (key pair, security group, launch
# template), with its own first boot (no volume, no Docker). The commit checked out here is sent
# as it is (git archive HEAD): nothing has to be pushed. The instance ends itself after 3 hours
# whatever happens. Results are copied back every minute; an instance taken back is replaced, and
# the new one runs only the tasks not yet finished. These are offline unit-test walks, not scenario harnesses.
set -euo pipefail
cmd=${1:-}; shift || true
repo="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
name=aow-harness-spot; tag=aow-spike-walks
types="${SPOT_TYPES:-c7a.16xlarge c7i.16xlarge c6a.16xlarge c6i.16xlarge c6id.16xlarge m7a.16xlarge m6i.16xlarge}"
region="${AWS_REGION:-$(aws configure get region)}"; export AWS_REGION="$region" AWS_PAGER=""
ec2() { aws ec2 "$@"; }
ids() { ec2 describe-instances --filters "Name=tag:Name,Values=$tag" "Name=instance-state-name,Values=pending,running" \
  --query 'Reservations[].Instances[].InstanceId' --output text; }
ssh_opts=(-o LogLevel=ERROR -o StrictHostKeyChecking=accept-new -o ConnectTimeout=10 -o BatchMode=yes -o ServerAliveInterval=15)
on() { local ip=$1; shift; ssh "${ssh_opts[@]}" "ubuntu@$ip" "$@"; }

case "$cmd" in
down)
  i=$(ids); [ -z "$i" ] || { ec2 terminate-instances --instance-ids $i >/dev/null; echo "terminating $i"; } ;;
run)
  out=${1:?out dir}; planners=${2:-today search search2}; sets=${3:-farm gen isl farmcurve gencurve}
  [ -z "$(ids)" ] || { echo "!! an instance is already running (spot-walks.sh down)"; exit 2; }
  sg=$(ec2 describe-security-groups --filters "Name=group-name,Values=$name" --query 'SecurityGroups[0].GroupId' --output text)
  me=$(curl -fsS https://checkip.amazonaws.com | tr -d '[:space:]')
  old=$(ec2 describe-security-groups --group-ids "$sg" --query 'SecurityGroups[0].IpPermissions[].IpRanges[].CidrIp' --output text)
  echo "$old" | tr '\t' '\n' | grep -qx "$me/32" || ec2 authorize-security-group-ingress --group-id "$sg" --protocol tcp --port 22 --cidr "$me/32" >/dev/null 2>&1 || true
  attempt() {
  ud=$(mktemp); printf '#!/bin/bash\nshutdown -h +180\ntouch /run/aow-ready\n' > "$ud"
  id=""
  for subnet in $(ec2 describe-subnets --filters Name=default-for-az,Values=true --query 'Subnets[].SubnetId' --output text); do
    for t in $types; do
      id=$(ec2 run-instances --launch-template "LaunchTemplateName=$name" --instance-type "$t" --subnet-id "$subnet" \
        --instance-market-options MarketType=spot --user-data "file://$ud" \
        --block-device-mappings 'DeviceName=/dev/sda1,Ebs={VolumeSize=60,VolumeType=gp3,DeleteOnTermination=true}' \
        --tag-specifications "ResourceType=instance,Tags=[{Key=Name,Value=$tag}]" \
        --query 'Instances[0].InstanceId' --output text 2>/dev/null) && [ -n "$id" ] && break 2
      id=""
    done
  done
  rm -f "$ud"
  [ -n "$id" ] || { echo "!! no spot instance of $types"; exit 1; }
  ip=""
  gone() { case "$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].State.Name' --output text 2>/dev/null)" in shutting-down|terminated|stopped|stopping) return 0;; esac; return 1; }
  teardown() { trap - EXIT INT TERM; echo "=== terminating $id $(date +%H:%M)"; ec2 terminate-instances --instance-ids "$id" >/dev/null 2>&1 || on "$ip" 'sudo shutdown -h now' || echo "!! terminate $id by hand"; [ -z "$ip" ] || ssh-keygen -R "$ip" >/dev/null 2>&1 || true; }
  trap teardown EXIT; trap 'exit 130' INT TERM
  ec2 wait instance-running --instance-ids "$id"
  ip=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].PublicIpAddress' --output text)
  type=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].InstanceType' --output text)
  echo "=== $id $type $(date +%H:%M)"
  for i in $(seq 1 60); do on "$ip" test -e /run/aow-ready 2>/dev/null && break; [ "$i" -lt 60 ] || { echo "!! not ready"; exit 1; }; ! gone || return 1; sleep 10; done
  sdk=$(sed -n 's/.*"version": "\(.*\)".*/\1/p' "$repo/global.json")
  git -C "$repo" archive HEAD | on "$ip" 'mkdir -p src && tar -C src -xf -' || return 1
  # What an instance taken back had finished is sent up again: its tasks are not run twice.
  mkdir -p "$out"; rsync -az -e "ssh ${ssh_opts[*]}" "$out/" "ubuntu@${ip}:out/" || return 1
  on "$ip" "set -e; curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --version $sdk >/dev/null
    cd src && ~/.dotnet/dotnet build Tests/AgOpenWeb.Services.Tests/ -c Release 2>&1 | grep -E ' error |Build succeeded|Elapsed' | sort -u" || return 1
  echo "=== built, $(on "$ip" nproc) threads $(date +%H:%M)"
  on "$ip" "cat > walks.sh" <<'EOF'
#!/bin/bash
# Every (set, planner, shard) is one task in a queue worked by all the threads: a thread that
# finishes takes the next task, so no thread waits for a set's slowest walks.
cd ~/src; n=$(nproc); shards=128
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_gcServer=0
export SPIKE_MAX_POSES=5000
[ -n "$SPIKE_ONLY" ] && export SPIKE_ONLY || unset SPIKE_ONLY   # only the walks whose id has this in it (snake1)
one() { # set planner shard
  set=$1; pl=$2; i=$3; d=~/out/$set-$pl; mkdir -p $d
  ! grep -qs "Passed!" $d/s1-$i.log || return 0   # finished on an instance that was taken back
  case $set in gen) export SPIKE_FIELDS=gen:36:7;; isl) export SPIKE_FIELDS=isl:18:11;; farmcurve) export SPIKE_TRACKS=curve;; gencurve) export SPIKE_TRACKS=curve SPIKE_FIELDS=gen:18:7;; esac
  # app: the app's own state machine with the search planner behind its turn builder.
  # app+NAME=value: the same with one setting (app+SPIKE_NEAR=50); its results go to their own folder.
  case $pl in app+*) export "${pl#app+}"; pl=app;; esac
  if [ $pl = app ]; then export AGOPENWEB_UTURN_PLANNER=search; pl=today; fi
  SPIKE_PLANNER=$pl SPIKE_OUT=$d/s1-$i.jsonl SPIKE_SHARD=$i/$shards dotnet test Tests/AgOpenWeb.Services.Tests/bin/Release/net10.0/AgOpenWeb.Services.Tests.dll --filter FullyQualifiedName~TurnSpikeS1 > $d/s1-$i.log 2>&1
}
export -f one; export shards
# The slowest planner's tasks first, so the long ones are not left for the end.
for pl in $(echo $PLANNERS | tr ' ' '\n' | tac); do for i in $(seq 0 $((shards - 1))); do for set in $SETS; do echo "$set $pl $i"; done; done; done \
  | xargs -P $n -L 1 bash -c 'one $0 $1 $2'
for d in ~/out/*; do echo "$(basename $d): $(cat $d/s1-*.jsonl | wc -l) walks"; done
echo "finished $(date +%H:%M)"
echo ALL-DONE
EOF
  on "$ip" "chmod +x walks.sh; SPIKE_ONLY='${SPIKE_ONLY:-}' PLANNERS='$planners' SETS='$sets' nohup ./walks.sh > walks.log 2>&1 < /dev/null &"
  n=0
  while :; do
    if got=$(on "$ip" "tail -n +$((n + 1)) walks.log" 2>/dev/null); then
      [ -z "$got" ] || { echo "$got"; n=$((n + $(echo "$got" | wc -l))); }
      # Results come back every minute: an instance taken back loses only the tasks it was on.
      rsync -az -e "ssh ${ssh_opts[*]}" "ubuntu@${ip}:out/" "$out/" 2>/dev/null || true
      [[ "$got" != *ALL-DONE* ]] || break
      echo "-- $(date +%H:%M) $(grep -ls 'Passed!' "$out"/*/s1-*.log 2>/dev/null | wc -l | tr -d ' ') tasks finished"
    elif gone; then echo "!! $id was taken back $(date +%H:%M)"; trap - EXIT; return 1
    fi
    sleep 60
  done
  rsync -az -e "ssh ${ssh_opts[*]}" "ubuntu@${ip}:out/" "$out/"
  echo "=== results in $out $(date +%H:%M)"
  teardown; return 0
  }
  for try in 1 2 3 4; do attempt && exit 0; teardown >/dev/null 2>&1 || true; echo "=== again on a new instance (try $((try + 1)))"; sleep 20; done
  echo "!! taken back four times"; exit 1
  ;;
*) sed -n 5,14p "$0"; exit 2 ;;
esac
