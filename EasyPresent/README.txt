EasyPresent - lyrics and video projection for Windows
=====================================================

TO INSTALL IT (most people)
  Run EasyPresent-Setup.exe from the download page or the Releases page. That is all.

TO RUN IT FROM THE SOURCE CODE
1. Install the free .NET 10 SDK:  https://dotnet.microsoft.com/download
2. Double-click  run.bat   (first start takes about a minute to build).
3. To share the app: double-click  make-installer.bat  to build  installer\EasyPresent-Setup.exe  (needs the free
   Inno Setup, installed once on this laptop). Anyone can run that Setup.exe; they need nothing else installed.
   Without Inno Setup, publish.bat makes a folder  publish\  that also runs on any Windows 10/11 laptop.

SHORTCUTS
  Ctrl+N   New song
  Ctrl+P   Present / stop presenting on the external screen
  Ctrl+T   Show / hide the text (video keeps playing)
  Ctrl+G   Glitch effect on / off for the line that is showing
  Ctrl+M   Mute / unmute the video sound
  Ctrl+B   Go to the Bible reference box (type John 3:16 and press Enter)
  Ctrl+L   Logo on / off (covers the whole screen with your logo)
  Ctrl+K   Fade to black / fade back in (the whole screen and the video sound; the slides keep moving underneath)
  Ctrl+E   Moving announcement on / off
  Right / Down / PageDown     Next slide
  Left / Up / PageUp          Previous slide
  Home / End                  First / last slide
  Esc (on the projector)      Close the output

HOW IT WORKS
- The left side is where you pick things (Songs, Bible, Media, Presentations, Assets, Settings).
  The right side is what the audience sees: the preview, the live buttons and the slides.
  Green always means "on the screen": the frame round the preview while you present, the live slide, the live tile.
- Slides: click one to show it, or use Back and Next (or the arrow keys). One notch of the mouse wheel moves one slide.
  Back and Next also turn PDF and PowerPoint pages. "Close page" takes a page off the screen.
- Live buttons: Text, Glitch, Logo, Alert, Black, Mute. Rest the mouse on one to see its shortcut.
  "Glitch look" opens the animation, effect and palette.
- Alert: a bar with moving words at the bottom or top of the screen, over whatever is showing. Press Alert, type, press Enter.
  Press Alert again to take it off. Settings > Announcement has the colours, height, font, speed and how often it repeats.
- Songs: search by title, number or any words in the lyrics. + adds a song, the bin deletes the selected one.
  Everything saves by itself. A blank line starts a new slide. [Chorus] or Verse 2 on its own line names the slide.
- Bible: type a place (John 3:16, jn 3:16-18, 1 cor 13) and press Enter, or pick book, chapter and verse and double-click.
  The whole chapter goes into the slides, so Next carries on reading. Ctrl+click / Shift+click picks several verses.
  Double-click a version to show the same verse in that version. "Find words in a verse" searches the open version.
  Recent keeps the scriptures you showed: double-click one to show it again.
  Choose, under the version list, picks which versions are listed.
  Comes with ten Bibles: KJV, AKJV, ASV, BBE, BSB, DARBY, NHEB, WBS, WEB and YLT. Import reads EasyWorship (.ewb), .json and Zefania .xml files.
  Make sure your licence for a translation (NIV, ESV, ...) allows you to use it this way.
- Media: add videos and images, or drop them on the page. Double-click a tile to use it.
  "Set as" makes it the song background, the scripture background or the logo. "Clear" takes the background or logo away.
- Assets: the same, for whole folders. "EasyPresent backgrounds" comes with the app: 6 videos and 8 pictures, free to use.
  EasyPresent never deletes or changes your own files. Removing something only takes it off the list in the app.
- Presentations: PDF and PowerPoint. PowerPoint files need Microsoft PowerPoint or LibreOffice on this laptop.
- Settings: short pages for songs, scripture, effects and the app.
  Songs and scripture each have their own text, transition, duration and background.
  Transitions: None, Fade, Dissolve, Slide, Push, Rise, Zoom, from 0.1 to 3 seconds. Preview shows one on the laptop.
- Only one screen connected? Present opens the output in a normal window so you can still test.

TWO LAPTOPS, ONE PERSON (the Link button)
  Everything the main laptop shows also appears on a second laptop, at the same moment: words, Bible, backgrounds, pages,
  logo, announcements and fade to black. Both need this version of EasyPresent and the same Wi-Fi, phone hotspot or
  network cable. No internet is needed.
  1. Main laptop: press Link, choose Sends. It shows a 6-digit code.
  2. Second laptop: press Link, choose Receives, type the code, press Receive. The picture then fills its screen.
  The code is only needed once. After that one press on Link is enough.
- Link on the main laptop turns sending off and on. While it is off, the second screen keeps the last slide, or goes black:
  Settings > Two laptops.
- The first time a background is used it is copied to the second laptop. After that it starts there at once.
  What is in the Media tab is copied ahead of time, so put long videos there before the service.
- If the connection drops, the second screen keeps the last slide and connects again by itself.
- On the second laptop: Esc leaves the full screen (when it has no other screen), Present brings it back, Ctrl+M turns its sound on or off.
- Main laptop not found? Some guest Wi-Fi keeps laptops apart. Use a phone hotspot or a cable, or type the main laptop's
  address in Settings > Two laptops.

UPDATES
  EasyPresent looks for a newer version when it starts, and shows a bar at the top when there is one. Press Update:
  it downloads, closes, updates and opens again. Your songs and settings are kept. Nothing happens while you are presenting.
  Settings > About and updates has "Check now", and saves a copy of your songs or adds songs from a copy.

WHERE YOUR DATA IS
  (If you used the old StageLight, your songs and settings are copied across the first time.)
  %AppData%\EasyPresent\songs.json     your songbook (a .bak copy is kept)
  %AppData%\EasyPresent\videos.json    video library
  %AppData%\EasyPresent\presentations.json  presentation list
  %AppData%\EasyPresent\assets.json  Assets folders
  %AppData%\EasyPresent\Bibles\       Bibles you imported
  %AppData%\EasyPresent\settings.json  styles and glitch settings
  %AppData%\EasyPresent\cache\            converted PowerPoint pages (safe to delete)
  %AppData%\EasyPresent\linked\           backgrounds copied from the main laptop (safe to delete)
  %AppData%\EasyPresent\errors.log     only if something went wrong

TIPS FOR SMOOTHNESS
- The projector window does not appear in Alt+Tab, like a normal presentation screen.
- 1080p H.264 .mp4 videos play best. Very large 4K files cost more.
- The glitch effect costs nothing when it is switched off.

VIDEOS
  Any common kind of video works: MP4, MOV, MKV, WebM, AVI, WMV, FLV, TS, VOB, 3GP, OGV and more.
  When Windows cannot play one by itself, EasyPresent makes an MP4 copy the first time (a message shows how far it is)
  and keeps it in %AppData%\EasyPresent\converted, so next time it starts at once. Your original file is never changed.
  Files that are damaged or copy-protected cannot be converted.
  This uses ffmpeg (https://ffmpeg.org, GPL build), a separate program installed in the "ffmpeg" folder beside EasyPresent.

CREDITS AND LICENCES
  See THIRD-PARTY-NOTICES.txt in the same folder as the app, or Settings > About and updates.
