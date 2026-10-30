## Summary

<!-- What does this PR do and why? One or two sentences. -->

Closes #

## What changed in the code

<!--
Required. Explain the change by looking at the code you wrote, not just listing file names.
For each file or component touched, describe:
  - what you changed (new types/methods, changed behavior, removed code)
  - why it was done that way (design choices, alternatives you considered and rejected)
  - anything a reviewer should look at closely (edge cases, protocol details, EF Core internals)
A PR with a missing or generic explanation ("fixes the bug", "refactoring") will be sent back.
-->

## How it was tested

<!--
Which tests did you add or update? How can a reviewer run them?
Say whether they need a Turso Cloud database (cloud-gated tests are run by a maintainer).
-->

## AI assistance

- [ ] No AI tool was used for this change.
- [ ] An AI tool was used (name it: ___________). I have read, understood and verified every line,
      and the explanation above is accurate and describes what the code really does.

AI tools are welcome, but the author is fully responsible for the contribution and must be able
to explain it.

## Checklist

- [ ] The PR targets `dev` and is scoped to a single issue.
- [ ] Tests were added or updated for the changed behavior.
- [ ] The build has no new warnings.
- [ ] `CHANGELOG.md` has a line under `[Unreleased]`.
- [ ] `README.md` is updated for user-visible changes (install, usage, limits, connection string).
- [ ] README not affected (only tick if the change is invisible to users; the docs check reads this box).
- [ ] If a construct cannot be translated for Turso/libSQL, it fails loudly with a clear
      exception instead of producing incorrect SQL.
- [ ] No auth token or full database URL appears in code, tests, logs or this description.
