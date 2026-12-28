# EasyPresent

Lyrics, scripture, backgrounds and announcements on a projector, from a Windows laptop.

**Download:** [EasyPresent-Setup.exe](https://github.com/Praise-001/EasyPresent/releases/latest/download/EasyPresent-Setup.exe)
(Windows 10 or 11, 64-bit). Nothing else needs installing. After that, EasyPresent offers new versions by itself.

## Publishing a new version

1. Upload the changed files into the right folders under `EasyPresent/`.
2. **Actions > Build installer > Run workflow** builds a test installer without publishing anything.
3. When it works, publish a release with a new lowercase tag, one number higher (`v1.0.9`). GitHub builds `EasyPresent-Setup.exe`
   and attaches it. From then on every installed copy offers it to its user. What you write in the release is what "What is new" opens.

Parts made by others: see `EasyPresent/THIRD-PARTY-NOTICES.txt`.
