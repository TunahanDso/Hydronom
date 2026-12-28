# Licence texts that packages leave out

`package-studio.ps1` copies the licence files that a NuGet package or crate ships. The packages in `index.json` ship none. Their texts come from the source commit that each package names, unchanged:

- MicroCom.Runtime names no commit; its text comes from the commit that last changed it.
- `hexf-parse` 0.2.1 declares CC0-1.0 and its repository had no licence file then. The repository has another licence today, so the text here is the one of Creative Commons.

The key contains the version. A new version makes the package script stop until its text has been checked and added here.

This says nothing about the licence of Hydronom itself, which the repository does not state.
