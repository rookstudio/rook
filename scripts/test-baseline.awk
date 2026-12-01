# Read a `dotnet test` console log and print one `assembly=passed+skipped` line per test
# assembly. The baseline records the promise the suite makes; the gate compares the current
# total against it so a silently deleted test is a red gate, not a smaller green result.
#
# Input lines look like:
#   Passed!  - Failed:     0, Passed:    49, Skipped:     0, Total:    49, ... - Re.Host.Tests.dll (net10.0)
# The Total field is not used: it must equal passed+skipped, and using our own sum keeps the
# baseline honest if the runner ever reports the two apart.
match($0, /Failed: *[0-9]+, Passed: *[0-9]+, Skipped: *[0-9]+, Total: *[0-9]+/) {
    counts = substr($0, RSTART, RLENGTH)
    passed = 0
    skipped = 0
    n = split(counts, fields, ", ")
    for (i = 1; i <= n; i++) {
        split(fields[i], pair, ": *")
        if (pair[1] == "Passed") passed = pair[2] + 0
        else if (pair[1] == "Skipped") skipped = pair[2] + 0
    }
    n = split($0, parts, " - ")
    tail = parts[n]
    sub(/ \([^)]*\)$/, "", tail)
    sub(/.*\//, "", tail)
    sub(/\.dll$/, "", tail)
    if (tail == "") next
    if (!(tail in seen)) {
        seen[tail] = 1
        order[++count] = tail
    }
    pass_count[tail] += passed
    skip_count[tail] += skipped
}
END {
    for (i = 1; i <= count; i++)
        printf "%s=%d+%d\n", order[i], pass_count[order[i]], skip_count[order[i]]
}
