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
  Right / Down / PageDown     Next slide
  Left / Up / PageUp          Previous slide
  Home / End                  First / last slide
  Esc (on the projector)      Close the output

HOW IT WORKS
- Songbook (left): search by title, number or any words in the lyrics. "+ New song" adds one.
  Everything you type saves by itself. Nothing to confirm.
- Song tab (middle): a blank line between verses starts a new slide.
  A first line like [Chorus] or Verse 2 becomes the slide label.
- Click a slide on the right to put it on the screen. The preview shows exactly what the projector shows.
- Media tab: pick Videos or Images on the left, backgrounds appear as large preview tiles.
  "+ Add videos" / "+ Add images", or drag files onto the tiles. Double-click a tile to use it.
  The tile that is on screen is marked ON SCREEN. Videos loop; pictures stay still.
  "Fill screen" crops to fill the screen, or untick it to fit the whole picture.
  The files stay where they are; the library only remembers the location.
- Bible tab: the versions are listed down the left (SCRIPTURES), then books, chapters and verses.
  Click a version to browse it; DOUBLE-CLICK a version to show the verse that is on the screen in that
  version straight away (the chapter stays loaded, so NEXT keeps working). Or type a place in the box
  (John 3:16, jn 3:16-18, 1 cor 13, Psalm 23) and press Enter. Double-click a verse (or press Enter)
  to put it on the screen: the whole chapter goes into the Slides list, so NEXT and the arrow keys carry on
  with the next verses. Ctrl+click / Shift+click picks several verses to show together.
  "Whole chapter to slides" and "Previous / Next chapter" load a chapter without changing the screen.
  Options: verses per slide (1 to 6), show the reference (John 3:16), show the Bible version (KJV), verse numbers.
  Bibles that come with the app: KJV (King James Version) and BBE (Bible in Basic English), both public domain.
  More Bibles: "Import Bible..." reads EasyWorship Bible files (.ewb, both the newer and the older kind),
  plus .json and Zefania .xml files. You can pick several at once. A copy is kept in
  %AppData%\EasyPresent\Bibles. To remove an imported Bible, delete its file from that folder.
  Your original files are never changed. Make sure your licence for a translation (NIV, ESV, ...)
  allows you to use it this way.
- Logo: in the Media or Assets tab click a picture or video and press "Set as logo" (it gets a LOGO badge).
  Press Ctrl+L (or the Logo button) to cover the whole screen with it, and again to go back.
  The logo is fitted inside the screen, never stretched, on black. A video logo loops (muted).
  The lyrics, slides and background carry on underneath. The choice is remembered.
- Assets tab: "+ Add folder" (or drag folders in). Every picture and video inside shows as a tile,
  mixed together; "Show: All / Videos / Images" filters them. Any other kind of file in the folder is
  never shown. "Include subfolders" looks inside folders within it. New files appear when you open the
  tab again or click Refresh. Double-click a tile to use it as the background, or "Set as logo".
  Folders are only remembered, nothing is copied or deleted.
- Presentations tab: drop PDF or PowerPoint files in (or "+ Add PDF / PowerPoint").
  Every page appears as a thumbnail. Click a page to put it on the screen, then use
  BACK and NEXT (buttons here and next to the preview, or the arrow keys / Space / PageUp / PageDown).
  Home / End jump to the first / last page. "Close slide" (or Esc) returns to lyrics and background.
  Pages are shown whole, with their own proportions: nothing is stretched, cropped or re-laid out.
  - PDF: drawn by the PDF engine built into Windows 10/11.
  - PowerPoint: converted once by Microsoft PowerPoint (exact fonts, layout, pictures), or by LibreOffice
    if PowerPoint is not installed. The result is remembered, so it opens instantly next time.
    Animations and transitions are not played: each slide is shown as one still page.
    If neither program is installed, save the file as PDF from PowerPoint and add the PDF.
  - Choosing a lyric slide takes the presentation page off the screen automatically.
- Style tab > Appearance: Light (default), Dark or System default (follows Windows). Only the control
  panel changes; the projector output is never affected.
- Bible tab > RECENT (under the Book and Chapter lists): every scripture you put on the screen is added here, newest
  first, and kept between sessions. Double-click one (or press Enter) to show it again in the version it was shown in.
  Only what you asked for is listed (not each verse NEXT moves on to). Delete removes the selected one, Clear empties
  the list, and the bar above the list can be dragged to resize it.
- Bible tab > Find a line (bottom bar, or Ctrl+F): type a few words of a verse, for example: for God so loved. The matches
  appear under the verses, in the open version. Click one to see it in the lists, double-click or Enter to put it on
  the screen, Esc to close the search.
- Style tab > Text style: font, size, bold/italic, colour, outline, shadow, 3x3 position, fade.
  There is also a switch there: "Hide the text when a picture is shown". With it on (the default), choosing a
  picture from Media or Assets takes the lyrics / verse off so the picture covers the whole screen.
  Click a slide (or press Ctrl+T) to bring the text back. Videos keep the text on top.
- Style tab > Scripture: scripture has its own look, separate from the lyrics.
  Verse text and Reference each have their own font, size, bold/italic, colour, outline, shadow, 3x3 position,
  margin and line spacing. Reference location: top of the screen, bottom of the screen, bottom on the last slide
  of the passage only, or inside the verse text. Also: show reference / version name / verse numbers,
  show the complete passage in the reference, abbreviate book names, start each verse on a new line,
  flow long verses onto more slides automatically, and show the reference only.
  Default background for scripture: choose a picture or video (here, with the "Scripture background" button,
  or by right-clicking a tile in Media / Assets). Whenever scripture is on the screen, that background is behind it,
  even if a video was playing. If you then pick a picture or video yourself, the scripture comes off the screen and
  your choice is shown; putting a verse up again brings the scripture background back.
  Style > Text style has the same for songs (BACKGROUND FOR SONGS): songs start with it and return to it after scripture.
- Right-click any picture or video in the Media or Assets tab: Use as background, Set as default song background,
  Set as default scripture background, Set as logo, Remove from list (Media only), Delete file (to the Recycle Bin).
- Glitch: pick the animation, effect and palette next to the preview, then press Ctrl+G.
  By default the glitch switches itself off when you go to the next slide.
  Style > Glitch tuning has sliders for every effect.
- Only one screen connected? Ctrl+P opens the output in a normal window so you can still test.

WHERE YOUR DATA IS
  (If you used the old StageLight, your songs and settings are copied across the first time.)
  %AppData%\EasyPresent\songs.json     your songbook (a .bak copy is kept)
  %AppData%\EasyPresent\videos.json    video library
  %AppData%\EasyPresent\presentations.json  presentation list
  %AppData%\EasyPresent\assets.json  Assets folders
  %AppData%\EasyPresent\Bibles\       Bibles you imported
  %AppData%\EasyPresent\settings.json  styles and glitch settings
  %AppData%\EasyPresent\cache\            converted PowerPoint pages (safe to delete)
  %AppData%\EasyPresent\errors.log     only if something went wrong

TIPS FOR SMOOTHNESS
- The projector window does not appear in Alt+Tab, like a normal presentation screen.
- 1080p H.264 .mp4 videos play best. Very large 4K files cost more.
- The glitch effect costs nothing when it is switched off.

VIDEOS THAT WILL NOT PLAY
  MP4 (H.264) always plays. WebM and MKV videos need a free add-on from the Microsoft Store:
  install "VP9 Video Extensions" and "Web Media Extensions", then try again. Or convert the video to MP4.
