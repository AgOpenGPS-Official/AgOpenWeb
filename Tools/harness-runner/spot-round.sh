#!/bin/bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# A whole harness round on one AWS spot instance: started for the round, terminated when it ends.
#
#   spot-round.sh setup                       once per account and region (and after changing it)
#   spot-round.sh run <fix ref> <base ref> [out dir]
#   spot-round.sh watch [out dir]             follow a round again (after Ctrl-C or a lost network)
#   spot-round.sh status | down               what is running; terminate it
#
# Why: a round is a short burst of work (all eleven harnesses, fix and base, about 35 thread-hours
# the first time against a base) and nothing between rounds. One 64-core spot instance runs every
# container of the round at once, the fix and the base on the same machine, for about a dollar a
# round; the harness host (six cores) takes 90 minutes or more for the fix side alone. A round
# still takes as long as its longest piece. Its runs share a CPU budget of three times the
# instance's threads (SPOT_CPU_BUDGET), as they are paced.
#
# How: `setup` makes, in AWS_REGION (or the CLI's default), a key pair from SPOT_KEY (default
# ~/.ssh/id_ed25519.pub), a security group, an EBS volume (SPOT_VOLUME_GB, default 200) that holds
# the cache (/data/cache: the mirror, the builds, the base results, NuGet), a clone of the
# repository and the rounds' results from one round to the next, and a launch template.
# `run` asks for one instance of SPOT_TYPES (price-capacity-optimized, in the volume's zone; types
# with a local NVMe disk, where Docker keeps the image and the containers; SPOT_FALLBACK_TYPES, with
# Docker on the volume and the round held to the threads, when none of them is to be had), opens
# SSH to this machine's address only, attaches the volume, puts the clone at the fix with this
# checkout's harness tooling over it, and starts run-round.sh on the instance, nothing sent to
# GitHub (the refs must be pushed). From then on this side only follows the round's log: Ctrl-C or
# a lost network leave the round running, and `watch` follows it again. When it ends, its results
# are copied to the out dir and the instance is terminated. An instance ends itself an hour after
# its round if nobody came for the results (they stay on the volume, in /data/rounds), and
# SPOT_MAX_HOURS (default 4) after it starts whatever happens.
# A spot instance can be taken back with two minutes' notice. The round's script on the instance
# watches for the notice (the instance metadata's spot/instance-action, every 5 s), says so in the
# round's log and leaves /data/rounds/<round>.reclaimed on the volume. This side then asks for
# another instance and begins the same round again there, SPOT_RETAKES times (default 2): the
# comparisons that had ended are kept (run-round.sh, RESUME), the base results are in the cache,
# and only what was running is run again.
#
# The AWS CLI must be configured (`aws configure`) with a user allowed: ec2 Describe*, CreateFleet,
# RunInstances, CreateTags, TerminateInstances, CreateLaunchTemplate, DeleteLaunchTemplate,
# CreateSecurityGroup, AuthorizeSecurityGroupIngress, RevokeSecurityGroupIngress, ImportKeyPair,
# CreateVolume, AttachVolume, ModifyVolume (the volume's throughput), ssm:GetParameters (the Ubuntu image), and iam:CreateServiceLinkedRole
# (EC2 Fleet's role, the first time).
set -euo pipefail
[ $# -ge 1 ] || { sed -n 5,40p "$0"; exit 2; }
cmd=$1; shift
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
name=aow-harness-spot
# The types with a local NVMe disk first; the others only when none of those is to be had.
types="${SPOT_TYPES:-c6id.16xlarge c5ad.16xlarge m6id.16xlarge}"
fallback_types="${SPOT_FALLBACK_TYPES-c7a.16xlarge c7i.16xlarge c6a.16xlarge c6i.16xlarge m7a.16xlarge}"
max_hours="${SPOT_MAX_HOURS:-4}"
ctx=spot
command -v aws >/dev/null || { echo "!! the AWS CLI is not installed (brew install awscli; aws configure)"; exit 2; }
region="${AWS_REGION:-$(aws configure get region || true)}"
[ -n "$region" ] || { echo "!! no region: set AWS_REGION or run aws configure"; exit 2; }
export AWS_REGION="$region" AWS_PAGER=""
ec2() { aws ec2 "$@"; }

volume_id() {
  ec2 describe-volumes --filters "Name=tag:Name,Values=$name-cache" \
    --query 'Volumes[0].VolumeId' --output text | sed 's/^None$//'
}
running_ids() {
  ec2 describe-instances --filters "Name=tag:Name,Values=$name" \
    "Name=instance-state-name,Values=pending,running,stopping" \
    --query 'Reservations[].Instances[].InstanceId' --output text
}
sg_id() {
  ec2 describe-security-groups --filters "Name=group-name,Values=$name" \
    --query 'SecurityGroups[0].GroupId' --output text | sed 's/^None$//'
}

# The instance's first boot: the volume mounted at /data, holding Docker's data root and containerd's
# store (Ubuntu 24.04's Docker keeps images and containers in containerd's store, /var/lib/containerd,
# not in the data root: left on the 20 GB system disk it filled it and the first round waited for
# disk, 28 Nov 2026), Docker from Ubuntu,
# SSH open to the many connections a round makes at once (each docker command over the context is
# one), and the shutdown that ends it whatever happens on this side.
user_data() { # volume id
  local serial=${1/-/}
  cat <<EOF
#!/bin/bash
set -eux
shutdown -h +$(( max_hours * 60 ))
dev=/dev/disk/by-id/nvme-Amazon_Elastic_Block_Store_$serial
for i in \$(seq 1 300); do [ -e \$dev ] && break; sleep 2; done
blkid \$dev || mkfs.ext4 -q -L aowdata \$dev
mkdir -p /data && mount \$dev /data
# The rounds' cache (the mirror, the builds, the base results, NuGet) is /data/cache, the containers'
# /cache; it was the Docker volume aow-cache, moved here once.
if [ ! -d /data/cache ]; then
  if [ -d /data/docker/volumes/aow-cache/_data ]; then mv /data/docker/volumes/aow-cache/_data /data/cache; else mkdir /data/cache; fi
fi
# Docker's and containerd's data (the image, the containers and their builds) go on the instance's
# own NVMe disk when it has one (the "d" types): a round's 60 containers at once wrote 125 MB/s,
# the volume's limit, so a container took 35 s to start, and filled its 100 GB (28 Nov 2026). It
# goes with the instance, and the image is built again each round.
nvme=\$(lsblk -dnpo NAME,MODEL | awk '/Instance Storage/ {print \$1; exit}')
if [ -n "\$nvme" ]; then
  mkfs.ext4 -q -F -L aowscratch \$nvme && mkdir -p /scratch && mount \$nvme /scratch
  store=/scratch
  rm -rf /data/docker /data/containerd
else
  store=/data
  # A volume laid out before containerd's store was on it has Docker records of images whose data
  # was on a system disk long gone (a build then fails: "content digest ... not found"): afresh.
  [ -e /data/.layout-2 ] || { rm -rf /data/docker /data/containerd; touch /data/.layout-2; }
fi
mkdir -p /etc/docker && echo "{\"data-root\": \"\$store/docker\"}" > /etc/docker/daemon.json
mkdir -p \$store/containerd && ln -sfn \$store/containerd /var/lib/containerd
apt-get update -q && apt-get install -y -q docker.io
usermod -aG docker ubuntu
printf 'MaxStartups 200:30:400\nMaxSessions 200\n' > /etc/ssh/sshd_config.d/aow-harness.conf
systemctl reload ssh
touch /run/aow-ready
EOF
}

ssh_opts=(-o StrictHostKeyChecking=accept-new -o ConnectTimeout=10 -o BatchMode=yes -o ServerAliveInterval=15)
on() { local ip=$1; shift; ssh "${ssh_opts[@]}" "ubuntu@$ip" "$@"; }
# Follows a round on its instance (its log, as it grows) until it has ended, copies its results to
# the out dir and terminates the instance. A lost connection is waited out: the round runs on.
# Returns 75 when the instance was taken back (the notice seen, or the instance found gone).
follow() { # instance id, ip, round id, out dir
  local id=$1 ip=$2 rid=$3 out=$4 n=0 got rc="" lost=0 state
  echo "=== following round $rid on $id (Ctrl-C leaves it running; spot-round.sh watch picks it up)"
  while :; do
    # The end first, then the log: the log is complete once the end is written.
    if rc=$(on "$ip" "cat /data/rounds/$rid.rc 2>/dev/null || true" 2>/dev/null) \
        && got=$(on "$ip" "tail -n +$(( n + 1 )) /data/rounds/$rid.log" 2>/dev/null); then
      [ $lost = 0 ] || echo "-- connected again $(date +%H:%M)"; lost=0
      [ -z "$got" ] || { echo "$got"; n=$(( n + $(echo "$got" | wc -l) )); }
      [ -z "$rc" ] || break
      # The two minutes' notice: nothing more comes of this instance.
      if on "$ip" "test -e /data/rounds/$rid.reclaimed" 2>/dev/null; then
        echo "!! $id is being taken back $(date +%H:%M) (what had ended is on the volume in /data/rounds/$rid)"; return 75
      fi
    else
      [ $lost = 1 ] || echo "-- lost the instance $(date +%H:%M); the round runs on, retrying"
      lost=1
      state=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].State.Name' --output text 2>/dev/null || echo unknown)
      case "$state" in shutting-down|terminated|stopped|stopping)
        echo "!! $id is $state: taken back mid-round, or ended itself (results, if any, on the volume in /data/rounds/$rid)"; return 75 ;;
      esac
    fi
    sleep 20
  done
  mkdir -p "$out"
  on "$ip" "tar -C /data/rounds/$rid -cf - ." | tar -C "$out" -xf - \
    && on "$ip" cat "/data/rounds/$rid.log" > "$out/round.log" \
    || { echo "!! the results did not copy: the instance is left running (spot-round.sh watch, then down)"; exit 1; }
  # The round ran in /data/rounds/$rid there: its reports and logs name that folder.
  echo "=== results in $out $(date +%H:%M)"
  echo "=== terminating $id $(date +%H:%M)"
  ec2 terminate-instances --instance-ids "$id" >/dev/null || echo "!! terminate $id by hand (spot-round.sh down)"
  ssh-keygen -R "$ip" >/dev/null 2>&1 || true
  exit "$rc"
}

case "$cmd" in
setup)
  key="${SPOT_KEY:-$HOME/.ssh/id_ed25519.pub}"
  [ -f "$key" ] || { echo "!! no public key $key (SPOT_KEY)"; exit 2; }
  if ! ec2 describe-key-pairs --key-names "$name" >/dev/null 2>&1; then
    ec2 import-key-pair --key-name "$name" --public-key-material "fileb://$key" >/dev/null
    echo "key pair $name from $key"
  fi
  vpc=$(ec2 describe-vpcs --filters Name=is-default,Values=true --query 'Vpcs[0].VpcId' --output text)
  [ "$vpc" != None ] || { echo "!! no default VPC in $region"; exit 2; }
  sg=$(sg_id)
  if [ -z "$sg" ]; then
    sg=$(ec2 create-security-group --group-name "$name" --vpc-id "$vpc" \
      --description "AgOpenWeb harness rounds: SSH from the machine running the round" --query GroupId --output text)
    echo "security group $sg"
  fi
  vol=$(volume_id)
  if [ -z "$vol" ]; then
    az="${SPOT_AZ:-$(ec2 describe-availability-zones --query 'AvailabilityZones[?State==`available`]|[0].ZoneName' --output text)}"
    vol=$(ec2 create-volume --availability-zone "$az" --size "${SPOT_VOLUME_GB:-200}" --volume-type gp3 \
      --tag-specifications "ResourceType=volume,Tags=[{Key=Name,Value=$name-cache}]" --query VolumeId --output text)
    echo "volume $vol in $az (Docker's data, kept between rounds)"
  fi
  ec2 delete-launch-template --launch-template-name "$name" >/dev/null 2>&1 || true
  ud=$(user_data "$vol" | base64 | tr -d '\n')
  ec2 create-launch-template --launch-template-name "$name" --launch-template-data "$(cat <<EOF
{
  "ImageId": "resolve:ssm:/aws/service/canonical/ubuntu/server/24.04/stable/current/amd64/hvm/ebs-gp3/ami-id",
  "KeyName": "$name",
  "SecurityGroupIds": ["$sg"],
  "InstanceInitiatedShutdownBehavior": "terminate",
  "BlockDeviceMappings": [{"DeviceName": "/dev/sda1", "Ebs": {"VolumeSize": 20, "VolumeType": "gp3", "DeleteOnTermination": true}}],
  "TagSpecifications": [{"ResourceType": "instance", "Tags": [{"Key": "Name", "Value": "$name"}]}],
  "UserData": "$ud"
}
EOF
)" >/dev/null
  echo "launch template $name in $region: ready (spot-round.sh run <fix> <base>)"
  ;;

status)
  ids=$(running_ids)
  if [ -z "$ids" ]; then echo "no instance"; else
    ec2 describe-instances --instance-ids $ids --query \
      'Reservations[].Instances[].[InstanceId,InstanceType,State.Name,Placement.AvailabilityZone,PublicIpAddress,LaunchTime]' --output text
  fi
  ;;

down)
  ids=$(running_ids)
  [ -z "$ids" ] || { ec2 terminate-instances --instance-ids $ids >/dev/null; echo "terminating $ids"; }
  ;;

run)
  [ $# -ge 2 ] || { sed -n 8p "$0"; exit 2; }
  fix=$1; base=$2; out="${3:-./harness-out/spot-$(date +%m%d-%H%M)}"
  fixsha=$(git -C "$repo" rev-parse "$fix^{commit}") && basesha=$(git -C "$repo" rev-parse "$base^{commit}") \
    || { echo "!! no such commit here (git fetch?)"; exit 2; }
  [ -z "$(running_ids)" ] || { echo "!! an instance is already running (spot-round.sh status / down)"; exit 2; }
  vol=$(volume_id); sg=$(sg_id)
  [ -n "$vol" ] && [ -n "$sg" ] || { echo "!! run spot-round.sh setup first"; exit 2; }
  az=$(ec2 describe-volumes --volume-ids "$vol" --query 'Volumes[0].AvailabilityZone' --output text)
  subnet=$(ec2 describe-subnets --filters "Name=availability-zone,Values=$az" Name=default-for-az,Values=true \
    --query 'Subnets[0].SubnetId' --output text)

  # SSH from this machine's address only, as it is now.
  me=$(curl -fsS https://checkip.amazonaws.com | tr -d '[:space:]')
  # One address a line: the CLI's text output puts tabs between several, and the test below for "this machine's is
  # there already" looked for it between spaces. With two addresses in the group (this one and an old one) the old
  # one was taken out, this one was added a second time, and AWS refused it as a duplicate: no round started.
  old=$(ec2 describe-security-groups --group-ids "$sg" --query 'SecurityGroups[0].IpPermissions[].IpRanges[].CidrIp' --output text | tr -s '[:space:]' '\n')
  for c in $old; do [ "$c" = "$me/32" ] || ec2 revoke-security-group-ingress --group-id "$sg" --protocol tcp --port 22 --cidr "$c" >/dev/null; done
  grep -qxF "$me/32" <<< "$old" || ec2 authorize-security-group-ingress --group-id "$sg" --protocol tcp --port 22 --cidr "$me/32" >/dev/null

  request() { # instance types: one spot instance of them, its id (empty when none), errors on stderr
    local overrides="" t fleet
    for t in "$@"; do overrides="$overrides{\"InstanceType\": \"$t\", \"SubnetId\": \"$subnet\"},"; done
    fleet=$(ec2 create-fleet --type instant --cli-input-json "$(cat <<EOF
{
  "Type": "instant",
  "TargetCapacitySpecification": {"TotalTargetCapacity": 1, "DefaultTargetCapacityType": "spot"},
  "SpotOptions": {"AllocationStrategy": "price-capacity-optimized"},
  "LaunchTemplateConfigs": [{
    "LaunchTemplateSpecification": {"LaunchTemplateName": "$name", "Version": "\$Latest"},
    "Overrides": [${overrides%,}]
  }]
}
EOF
)")
    echo "$fleet" | jq -r '.Instances[0].InstanceIds[0] // empty'
    echo "$fleet" | jq -r '.Errors[]? | "   \(.LaunchTemplateAndOverrides.Overrides.InstanceType): \(.ErrorMessage)"' >&2
  }
  rid="$(date +%m%d-%H%M)-${fixsha:0:8}"
  retakes="${SPOT_RETAKES:-2}"; taken=0
  while :; do # one instance; again when it is taken back
  id=$(request $types 2>"${TMPDIR:-/tmp}/aow-spot-errors" || true)
  if [ -z "$id" ] && [ -n "$fallback_types" ]; then
    echo "-- no instance with a local disk ($types); trying $fallback_types"; cat "${TMPDIR:-/tmp}/aow-spot-errors"
    id=$(request $fallback_types 2>"${TMPDIR:-/tmp}/aow-spot-errors" || true)
  fi
  [ -n "$id" ] || { echo "!! no spot instance:"; cat "${TMPDIR:-/tmp}/aow-spot-errors"; exit 1; }

  ip=""
  teardown() {
    trap - EXIT INT TERM
    echo "=== terminating $id $(date +%H:%M)"
    ec2 terminate-instances --instance-ids "$id" >/dev/null || echo "!! terminate $id by hand (spot-round.sh down)"
    [ -z "$ip" ] || ssh-keygen -R "$ip" >/dev/null 2>&1 || true
  }
  trap teardown EXIT
  trap 'exit 130' INT TERM

  ec2 wait instance-running --instance-ids "$id"
  type=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].InstanceType' --output text)
  ip=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].PublicIpAddress' --output text)
  echo "=== $id $type in $az at $ip $(date +%H:%M)"
  # The last round's instance lets go of the volume as it terminates, which can take a minute.
  ec2 wait volume-available --volume-ids "$vol"
  ec2 attach-volume --volume-id "$vol" --instance-id "$id" --device /dev/sdf >/dev/null

  for i in $(seq 1 90); do
    on "$ip" test -e /run/aow-ready 2>/dev/null && break
    [ "$i" -lt 90 ] || { echo "!! the instance was not ready after 15 minutes"; exit 1; }
    sleep 10
  done
  # Images and containers must be on the volume, not the system disk (see user_data).
  want=$(on "$ip" 'mountpoint -q /scratch && echo /scratch || echo /data')
  store=$(on "$ip" 'findmnt -n -o TARGET -T "$(readlink -f /var/lib/containerd)"')
  [ "$store" = "$want" ] || { echo "!! containerd's store is on $store, not $want: run spot-round.sh setup again"; exit 1; }
  ncpu=$(on "$ip" nproc)
  echo "=== ready, $ncpu threads, Docker on $( [ "$want" = /scratch ] && echo "the local NVMe disk" || echo "the volume") $(date +%H:%M)"

  # The round runs on the instance, not from here: run from here, every docker command of the round
  # went over SSH (a container started every 16 s, each start waiting on the last), and a dropped
  # network would have ended the round. The instance has this repository in /data/src (cloned once,
  # fetched each round) at the fix, with this checkout's Tools/harness-runner and Tools/*.py over it (the round runs the tooling
  # as it is here, committed or not). The refs must be pushed: the containers fetch them from GitHub.
  # The harnesses are paced: a run uses about a third of a core, not the 2 or 4 it is held to, so
  # holding the round to the instance's threads left it at 2 % CPU with runs waiting (28 Nov 2026).
  # The budget is three times the threads (SPOT_CPU_BUDGET); a starved run still shows, as a pace
  # check behind (runner-compare.sh).
  # On the volume alone (no local disk) the round is held to the threads, as before: more runs at
  # once fill its 100 GB.
  if [ "$want" = /scratch ]; then budget="${SPOT_CPU_BUDGET:-$(( ncpu * 3 ))}"; else budget="${SPOT_CPU_BUDGET:-$ncpu}"; fi
  ec2 create-tags --resources "$id" --tags "Key=aow-round,Value=$rid" >/dev/null
  on "$ip" "set -e; sudo install -d -o ubuntu -g ubuntu /data/src /data/rounds; [ -d /data/src/.git ] || git clone -q https://github.com/AgOpenGPS-Official/AgOpenWeb.git /data/src
    git -C /data/src fetch -q origin '+refs/heads/*:refs/remotes/origin/*'
    for c in $fixsha $basesha; do git -C /data/src cat-file -e \$c^{commit} 2>/dev/null || git -C /data/src fetch -q origin \$c || { echo \"!! \$c is not on GitHub: push it\"; exit 1; }; done
    git -C /data/src checkout -q --force --detach $fixsha && git -C /data/src clean -qfd Tools" \
    || exit 1
  ( cd "$repo" && COPYFILE_DISABLE=1 tar -cf - Tools/harness-runner $(find Tools -maxdepth 1 -type f) ) | on "$ip" tar -C /data/src -xf - --warning=no-unknown-keyword
  # The working day at 4 ms a fix (25x, about 21 minutes), not its 8 (the nightly's, for GitHub's two
  # cores): measured on spot 28 Nov 2026 against rounds at 8, the same findings and no run behind.
  export AGOPENWEB_DAY_PACE="${AGOPENWEB_DAY_PACE:-4}"
  {
    { env | grep -E '^(AGOPENWEB_[A-Z0-9_]+|BASE_CACHE|RUN_TIMEOUT|CONFIG|MIN_FREE_GB|MAX_RUNS|SHARDS|CPUS)=' || true; } \
      | while IFS='=' read -r k v; do printf '%s=%q\n' "$k" "$v"; done
    echo "RUNNER_CONTEXT=default"; echo "GITHUB_PART=''"; echo "CPU_BUDGET=$budget"; echo "CACHE_VOLUME=/data/cache"
    # Begun again after an instance was taken back, the round keeps the comparisons that had ended.
    echo "RESUME=1"; echo "ROUND_RECLAIMED=/data/rounds/$rid.reclaimed"
    # The round's log in this machine's time, not the instance's UTC.
    tz=$(readlink /etc/localtime 2>/dev/null | sed -n 's#.*/zoneinfo/##p'); [ -z "$tz" ] || echo "TZ=$tz"
  } | on "$ip" "cat > /data/rounds/$rid.env"
  on "$ip" "cat > /data/rounds/$rid.sh" <<EOF
#!/bin/bash
# The round $rid: $fix ($fixsha) against $base ($basesha), started from spot-round.sh.
set -uo pipefail
cd /data/src
set -a; . /data/rounds/$rid.env; set +a
# The harness image, built when its files changed: it stays on the volume between rounds.
hash=\$(cat Tools/harness-runner/Dockerfile Tools/harness-runner/run-harness.sh | sha1sum | cut -c1-16)
if [ "\$(docker image inspect -f '{{index .Config.Labels "aow.hash"}}' aow-harness:latest 2>/dev/null)" != "\$hash" ]; then
  echo "=== building the harness image \$(date +%H:%M)"
  docker build -q --label "aow.hash=\$hash" -t aow-harness:latest Tools/harness-runner >/dev/null || { echo "!! the image did not build"; echo 2 > /data/rounds/$rid.rc; exit; }
fi
rm -f /data/rounds/$rid.reclaimed
# The two minutes' notice that the instance is taken back (the metadata answers 404 until then): said
# in this log and left on the volume, for run-round.sh and for the side that follows the round.
# /run/aow-reclaim-test stands for the notice, to try this without waiting for AWS.
(
  while sleep 5; do
    [ ! -e /data/rounds/$rid.rc ] || exit 0
    token=\$(curl -fsS -m 2 -X PUT -H 'X-aws-ec2-metadata-token-ttl-seconds: 60' http://169.254.169.254/latest/api/token 2>/dev/null) || continue
    if [ -e /run/aow-reclaim-test ] || curl -fsS -m 2 -H "X-aws-ec2-metadata-token: \$token" http://169.254.169.254/latest/meta-data/spot/instance-action >/dev/null 2>&1; then
      date > /data/rounds/$rid.reclaimed; sync
      echo "!! the instance is being taken back: two minutes' notice \$(date +%H:%M:%S)"
      exit 0
    fi
  done
) &
echo "=== round \$(date +%H:%M), CPU budget \$CPU_BUDGET"
Tools/harness-runner/run-round.sh $fixsha $basesha /data/rounds/$rid
rc=\$?
echo "=== round ended \$(date +%H:%M), exit \$rc"
echo \$rc > /data/rounds/$rid.rc
# Nobody came for the results (spot-round.sh watch): the instance ends itself in an hour; the
# results stay on the volume, in /data/rounds.
sudo shutdown -h +60 >/dev/null 2>&1
EOF
  on "$ip" "rm -f /data/rounds/$rid.reclaimed /data/rounds/$rid.rc; nohup setsid bash /data/rounds/$rid.sh > /data/rounds/$rid.log 2>&1 < /dev/null &"
  echo "=== round $rid started on the instance $(date +%H:%M)"
  # From here on this side only watches: leaving it (Ctrl-C, a closed lid, a lost network) leaves the
  # round running; spot-round.sh watch picks it up again.
  trap - EXIT INT TERM
  frc=0; follow "$id" "$ip" "$rid" "$out" || frc=$?
  [ $frc = 75 ] || exit $frc
  taken=$(( taken + 1 ))
  [ $taken -le "$retakes" ] || { echo "!! taken back $taken times: not begun again (SPOT_RETAKES=$retakes). What ended is on the volume in /data/rounds/$rid"; exit 1; }
  echo "=== beginning round $rid again on another instance ($taken of $retakes) $(date +%H:%M)"
  ssh-keygen -R "$ip" >/dev/null 2>&1 || true
  # AWS ends the instance itself; the volume is free when it has.
  ec2 terminate-instances --instance-ids "$id" >/dev/null 2>&1 || true
  ec2 wait instance-terminated --instance-ids "$id"
  done
  ;;

watch)
  ids=$(running_ids)
  [ -n "$ids" ] || { echo "!! no instance running (its results, if it finished, are on the volume in /data/rounds)"; exit 2; }
  id=${ids%% *}
  ip=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].PublicIpAddress' --output text)
  rid=$(ec2 describe-instances --instance-ids "$id" --query 'Reservations[0].Instances[0].Tags[?Key==`aow-round`].Value | [0]' --output text)
  [ "$rid" != None ] || { echo "!! $id runs no round (spot-round.sh down ends it)"; exit 2; }
  frc=0; follow "$id" "$ip" "$rid" "${1:-./harness-out/spot-$rid}" || frc=$?
  [ $frc != 75 ] || echo "!! taken back: run the round again (spot-round.sh run began it again by itself; watch does not know its refs)"
  exit $frc
  ;;

*) sed -n 5,40p "$0"; exit 2 ;;
esac
