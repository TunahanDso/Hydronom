# Repository guard observation

File: `scripts/check-repository.ps1`

Tracked `*.py` files are accepted only when the path matches:

```
^research/intelligence-lab/(hydronom_intelligence|tests)/[a-zA-Z0-9_/]+\.py$
```

`research/self-modeling/**/*.py` does not match. After these files are
tracked, `foundation.yml` will fail the repository guard on Ubuntu and
Windows.

This prototype does not edit the guard, the workflow, Intelligence Lab, or
`Hydronom.sln`. The conflict is reported for the coordinator.
