# Sorcha

Sorcha is a Dalamud plugin for Final Fantasy XIV that lets you try appearance mods on your own character before you
keep them. Pick a body part, browse your installed Penumbra mods, XIV Mod Archive or Glamour Dresser, and preview any of
them on your character in GPose with one click. Keep the result as a saved look, or exit and everything goes back.

![Sorcha previewing hairstyles, outfits and emotes on the player's own character in GPose](Sorcha/images/demo.gif)

Shown: the Jae Cut by Bld, Ronin by Bwahamut and Sampo by Oricalcon hairstyles; the FF7 Remake Cloud and Yuito
outfits by heiwa.astralis and Raykie's Dad Vibes by Cesar; the Hips Don't Lie by Yuki, Magic Reading by yllisne and
Kirby theme trumpet by unga bunga emotes.

## Requirements

- [Penumbra](https://github.com/xivdev/Penumbra), [Glamourer](https://github.com/Ottermandias/Glamourer) and
  [Brio](https://github.com/Etheirys/Brio), from the [Sea of Stars](https://github.com/Ottermandias/SeaOfStars)
  repository. `/sorcha` tells you which one is missing.
- Optional: [Chat 2](https://github.com/Infiziert90/ChatTwo) keeps your chat usable while the studio hides the HUD
  (turn off its "Hide when game UI is hidden" setting), and [Customize+](https://github.com/Aether-Tools/CustomizePlus)
  adds a butt size slider.
- Optional: Sorcha Refit, listed in the same repository as Sorcha, refits clothing and body piercings made for another body mod to
  yours when you preview them. A card that needs it has an Install Sorcha Refit button. It is the body refit from
  [Proteus](https://github.com/solona-m/proteus) on its own and installs beside Proteus, which you can keep or leave out.
  It is covered by the [Proteus Licence 2.0](https://github.com/sorcha-xiv/proteus/blob/sorcha/refit-ipc/LICENSE),
  including Part 1, section B.
- The XIV Mod Archive tab needs Microsoft's Edge WebView2 Runtime, included in Windows 10 and 11.

## Install

1. In game, open `/xlsettings`, go to Experimental, and add this address under Custom Plugin Repositories:

   ```text
   https://raw.githubusercontent.com/sorcha-xiv/Sorcha/main/repo.json
   ```

2. Click the plus button, then Save and Close.
3. Open `/xlplugins`, search for Sorcha and install it.

## Use

- `/sorcha` opens the studio. Pick a part on the left, then a mod or one of the game's own options. A card's icon
  installs and previews the mod; clicking the card opens its details.
- Current look lists the mods you have on. Click one to change its settings, or drag it up or down within its part: the
  top mod wins where two change the same thing.
- Summon any minion before entering GPose so your character has a companion slot. In Companions,
  pick a mount to ride or a minion to put beside you, even if you haven't unlocked it.
  The picker filters installed mods by model and searches XIV Mod Archive by name. Choose All mounts or
  All minions to browse the whole category. The selection ends when you leave the page and never unlocks
  or summons anything outside GPose. A saved look can keep the mod, but won't summon the companion.
- The bar under your character frames the face, upper body or full body. With a partner, Faces frames everyone's.
  Drag its icons to orbit, move or zoom the camera, or use the mouse on the scene: left-drag orbits, middle-drag moves,
  the wheel zooms and right-drag turns your character.
- Ctrl+H, or the bar's camera icon, hides the panels and Chat 2 for screenshots. Ctrl+H again or Escape shows them.
- Ctrl+Z undoes your last change. Exit, Escape or `/sorcha` again closes the studio and restores everything, asking
  first when you have a look you haven't kept. If the game closes in the middle of a look, the next `/sorcha` offers to
  restore it.
- Keep this look (Ctrl+S) saves the look and wears it on your character, and the studio stays open so you can go on to
  the next one. Saved looks lists, edits and wears your looks.
- When Sorcha can't tell which body mod an outfit or a body piercing was made for, its card shows a Made for menu. Pick
  the body and Sorcha refits from it.
- The flag beside a card's Fit to switch reports a refit that looks wrong or failed. It opens a filled-in GitHub issue in
  your browser, which needs a GitHub account and is public once you submit it.
- `/sorcha wear <look name>` and `/sorcha takeoff` work outside the studio, for example in a macro.
- Clothes and body piercings can be fitted only when one body mod is on for your character. When several are, the card names them.
- `/sorcha doctor` checks that the plugins Sorcha needs are loaded.
- To report any other problem, open the mod it happens with, then click the bug icon beside SORCHA or type
  `/sorcha report`. It copies a report to paste into a GitHub issue, which is public, or into a message.

Wearing a look needs a Penumbra collection assigned to Your Character, not the Base collection. Sorcha shows how to
set one up when needed.

## What Sorcha changes

Previews exist only in GPose and end when you exit. A worn look uses temporary Penumbra settings and Glamourer state on
your own character. Sorcha never edits the saved settings of other plugins or your mod files; it installs mods only
through Penumbra when you ask, and keeps its own files in its Dalamud configuration folder.

Sorcha searches XIV Mod Archive when you browse or request missing mods for a shared look. The Glamour Dresser tab
downloads one list of the site's one-click mods from this repository, updated daily, then the pictures and files of the
mods you look at from Glamour Dresser. Downloads can continue after you close the studio. A mod's page can lead to
Heliosphere, Mega, Google Drive or Patreon. For a public Trello
card, Sorcha checks its attachments for a single Mega file. For a bit.ly link, it asks bit.ly where the link leads. Nothing about your character is sent. A refit report
names the mod, its page, the bodies and sizes, the versions and what Sorcha Refit said, and only you can submit it.
A problem report is only copied to your clipboard. It lists your plugin versions, your character's race, gender and body
mods, the mods and options in your preview, and Sorcha's latest steps, never your character's name, your saved looks or
a folder on your PC.
Signing in to XIV Mod Archive, which shows NSFW mods, is optional and goes through Discord in a window Sorcha opens.

## Disclaimer

Sorcha is a free personal project, shared as is with no warranty of any kind (sections 15 and 16 of the license). Its
authors are not liable for anything that comes from using it. It runs only on your PC, so its authors cannot see, fix or
undo what happens there. Plugins like Sorcha go against Square Enix's terms of service, and using them can put your
account at risk. Mods come from their creators and from sites Sorcha does not run; Sorcha does not review them, so
install only what you trust.

## License

Sorcha is free software under the GNU Affero General Public License, version 3 (`LICENSE`). The libraries it ships and
their licenses are listed in `Sorcha/THIRD-PARTY-NOTICES.md`.

## Development

Sorcha builds with the .NET 10 SDK against the Brio, Glamourer and Penumbra plugins installed in Dalamud.
`tools\Invoke-SorchaValidation.ps1` runs the formatting check, the offline self-checks and the Release build.
