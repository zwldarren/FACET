#!/usr/bin/env bash
#
# Runs the test suites headless, so a change can be checked before it is merged - and the whole team runs the
# same command. Close the Unity Editor on this project first: a second Unity cannot open it.
#
#   EditMode   the simulation, the content table and the maps, no scene.
#   PlayMode   the shipped scene booting for real, through the driver and the views.
#
# Runs on Windows (Git Bash) and macOS: Tools/locate-unity.sh resolves the editor and hands back the path form
# the native Unity binary takes on that machine.
#
# Usage:  bash Tools/test.sh [EditMode|PlayMode]     (default: both, in that order)
#
# Results land in Logs/editmode.xml and Logs/playmode.xml, logs beside them. Exits non-zero when a suite fails,
# when it wrote no results, or when it had to be stopped.
#
# Two things this guards against, both seen in practice:
#   - Unity leaves its build helper (bee_backend) running for a while after it quits. A suite started on top of
#     it waits for the helper's lock with no output and no end. So each suite waits for the last one's helpers
#     to exit (up to 5 minutes) before it starts.
#   - A suite whose log stops growing for STALL_SECONDS (default 12 minutes) is stuck, not slow: it is stopped
#     and reported, instead of being waited on forever. Cold first runs import and compile for several minutes
#     but keep writing to the log while they do.
#
set -uo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
. "$PROJECT_ROOT/Tools/locate-unity.sh"

if [ ! -f "$UNITY_BIN" ]; then
    echo "error: no Unity editor binary at $UNITY_BIN." >&2
    exit 2
fi

STALL_SECONDS="${STALL_SECONDS:-720}"

case "${1:-all}" in
    EditMode) PLATFORMS="EditMode" ;;
    PlayMode) PLATFORMS="PlayMode" ;;
    all)      PLATFORMS="EditMode PlayMode" ;;
    *)        echo "usage: bash Tools/test.sh [EditMode|PlayMode]" >&2; exit 2 ;;
esac

# Is a Unity or its build helper still running? On macOS the helper is the same name without .exe.
unity_busy() {
    case "$(uname -s)" in
        Darwin) pgrep -x Unity >/dev/null 2>&1 || pgrep -f bee_backend >/dev/null 2>&1 ;;
        *)      tasklist 2>/dev/null | grep -qiE "^Unity\.exe|^bee_backend" ;;
    esac
}

stop_unity() {
    case "$(uname -s)" in
        Darwin) pkill -x Unity 2>/dev/null; pkill -f bee_backend 2>/dev/null ;;
        # A Git Bash PID is not a Windows PID, so the image names are what taskkill is given.
        *)      taskkill //F //IM Unity.exe >/dev/null 2>&1; taskkill //F //IM bee_backend.exe >/dev/null 2>&1 ;;
    esac
}

wait_for_quiet() {
    for _ in $(seq 1 150); do
        unity_busy || return 0
        sleep 2
    done
    return 1
}

fail=0
mkdir -p "$PROJECT_ROOT/Logs"
for platform in $PLATFORMS; do
    name="$(printf '%s' "$platform" | tr 'A-Z' 'a-z')"
    results="$PROJECT_ROOT/Logs/$name.xml"
    log="$PROJECT_ROOT/Logs/$name.log"

    echo "== FACET: $platform =="
    if ! wait_for_quiet; then
        echo "FAILED: $platform not started - a Unity is still running (is the Editor open on this project?)" >&2
        fail=1
        continue
    fi

    # Last run's results go first: a batchmode that aborts before the suite runs would otherwise leave
    # yesterday's green XML where the parse below reads it as today's pass.
    rm -f "$results" "$log"
    started=$(date +%s)
    "$UNITY_BIN" -batchmode -nographics \
        -projectPath "$(to_native "$PROJECT_ROOT")" \
        -runTests -testPlatform "$platform" \
        -testResults "$(to_native "$results")" \
        -logFile "$(to_native "$log")" &
    pid=$!

    # Watch the log's size, not its time stamp: Git Bash on Windows can report a file's modified time hours
    # off from `date`, and a size that has not moved is the honest signal.
    last=-1
    still=0
    stopped=0
    while kill -0 "$pid" 2>/dev/null; do
        sleep 20
        size=$(wc -c < "$log" 2>/dev/null || echo 0)
        if [ "$size" = "$last" ]; then still=$((still + 20)); else still=0; last=$size; fi
        if [ "$still" -ge "$STALL_SECONDS" ]; then
            echo "FAILED: $platform log has not moved for ${STALL_SECONDS}s - stopping it" >&2
            stop_unity
            stopped=1
            break
        fi
    done
    wait "$pid" 2>/dev/null || true
    echo "   took $(( $(date +%s) - started ))s"

    if grep -q "another Unity instance" "$log" 2>/dev/null; then
        echo "FAILED: $platform - the Editor has this project open: close it, or run the suite from the Editor." >&2
        fail=1
        continue
    fi
    if grep -q "Scripts have compiler errors" "$log" 2>/dev/null; then
        echo "FAILED: $platform - compiler errors:" >&2
        grep -E "error CS" "$log" | sort -u | head -20 >&2
        fail=1
        continue
    fi
    if [ "$stopped" = 1 ] || [ ! -f "$results" ]; then
        echo "FAILED: $platform wrote no results - see $log" >&2
        fail=1
        continue
    fi

    summary="$(grep -o '<test-run[^>]*>' "$results" | head -1)"
    total="$(printf '%s' "$summary" | sed -n 's/.*total="\([0-9]*\)".*/\1/p')"
    passed="$(printf '%s' "$summary" | sed -n 's/.*passed="\([0-9]*\)".*/\1/p')"
    failed="$(printf '%s' "$summary" | sed -n 's/.*failed="\([0-9]*\)".*/\1/p')"
    if printf '%s' "$summary" | grep -q 'result="Passed"'; then
        echo "OK - $platform: $passed of $total passed"
    else
        echo "FAILED: $platform - $failed of $total failed:" >&2
        # The failing cases by name, so the console says what broke without opening the XML.
        grep -o '<test-case [^>]*result="Failed"[^>]*>' "$results" | sed -n 's/.*fullname="\([^"]*\)".*/   \1/p' >&2
        fail=1
    fi
done

exit "$fail"
