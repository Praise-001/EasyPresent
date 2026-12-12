# EasyPresent

Lyrics, scripture and backgrounds on a projector, from a Windows laptop.

**Download:** go to *Releases* and get `EasyPresent-Setup.exe` (or `EasyPresent-Portable.zip`, which needs no install).
Windows 10 or 11, 64-bit. Nothing else needs installing.

## Publishing a new version (maintainer)

1. Commit and push to GitHub.
2. `git tag v1.0.1` then `git push origin v1.0.1`
3. GitHub Actions builds `EasyPresent-Setup.exe` and attaches it to the release (see `.github/workflows/release.yml`).

`docs/index.html` is a small download page. In the repository settings, turn on GitHub Pages for the `/docs` folder
and the page links straight to the newest installer.

## Building on your own computer

`run.bat` runs it, `publish.bat` makes a folder, `make-installer.bat` makes the installer (needs Inno Setup).
