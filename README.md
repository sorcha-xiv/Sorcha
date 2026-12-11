# Sorcha

Sorcha is a Dalamud plugin for Final Fantasy XIV that lets you try appearance mods on your own character before you
keep them. Pick a body part, click through the game's own options and the Penumbra mods you already have, and see each
one on your character right away. When you like the result, keep it; when you don't, Exit puts everything back.

## Requirements

- [Penumbra](https://github.com/xivdev/Penumbra) and [Glamourer](https://github.com/Ottermandias/Glamourer), which
  supply your mods and your character's appearance.
- [Brio](https://github.com/Etheirys/Brio), which Sorcha uses to show your character in GPose.

When one of them is missing or disabled, `/sorcha` says which and opens Dalamud's plugin installer on it; the studio
opens once all three are running. They come from the [Sea of Stars](https://github.com/Ottermandias/SeaOfStars)
repository, which you add the same way as Sorcha's below.

[Chat 2](https://github.com/Infiziert90/ChatTwo), from Dalamud's own plugin list, is optional. With it, your chat stays
usable while the studio hides the game's HUD; without it, the studio opens with no chat.

Things to set up once:

- If you use Chat 2, turn off "Hide when game UI is hidden" in its settings (`/chat2`, Display). It is on by default,
  and with it on your chat disappears while the studio is open. If it is still on, Sorcha says so before the studio
  opens, and you can open it without chat instead.
- Penumbra must have its mod folder set (its first-launch setup), or it cannot install the mods you pick.
- To keep a look on your character, give your character its own Penumbra collection (see Use below). A new Penumbra
  uses one collection for everyone, and Sorcha does not wear a look on that one.

The XIV Mod Archive tab needs Microsoft's Edge WebView2 Runtime. Windows 10 and 11 have it; on Linux or macOS (Wine)
it is usually missing, and that tab then says so while your installed mods keep working.

## Install

1. In game, open `/xlsettings`, go to Experimental, and add this address under Custom Plugin Repositories:

   ```text
   https://raw.githubusercontent.com/sorcha-xiv/Sorcha/main/repo.json
   ```

2. Click the plus button, then Save and Close.
3. Open `/xlplugins`, search for Sorcha and install it.

## Use

- `/sorcha` opens the studio. Your character appears in GPose, facing you, alone: other players, NPCs and minions are
  hidden while the studio is open and come back when you exit. The first time, Sorcha shows the notice under
  Disclaimer below and opens once you accept it.
- Choose a section on the left and a part above the list. Each part lists mods in two tabs: XIV Mod Archive's mods for
  that part, with gender, race and order filters under the filter icon beside the search (gold while a filter
  narrows the list), and your installed mods. The parts follow what XIV Mod Archive tells
  apart: Face (sculpts, eyes, makeup and every other face mod), Hair and Body (body mods, scaling and skins).
- Character, under the mod sections, holds the game's own options, as in the character creator: Face (face, jaw,
  nose, facial features), Eyes, Mouth, Hair, Paint (face paint), Body (race, clan, gender, height, bust size, skin) and Outfit (one row per
  equipment slot with the game's own gear and dyes, then Glasses). A face sculpt's details also offer the Face choice, since a sculpt replaces
  one face, and a hair mod Sorcha can't match to a hairstyle offers the Hairstyle choice. Clothes and Tattoos also filter by body mod (Bibo+, Gen3, RUE+, YAB,
  Lavabod, LaRue, RueXB+, Neolithe, Tre or TBSE), since most of their mods fit only the body they were made for. It starts on the body mod your
  character uses when Sorcha recognizes exactly one for its gender, and it relies on the authors' tags on XIV Mod
  Archive, so a mod that names its body only in its title or description doesn't show under that filter. Rest the pointer on a card to see its picture larger (only while no details are open). Click a card to open its
  details beside the list (pictures, description, settings, similar mods); the icon on the card downloads, installs and previews it,
  or previews and takes off an installed one.
- Bust size goes up to 300 and height up to 200, past the character creator's 100; height 125 is a quarter taller
  than your clan's tallest. Past 100 each uses a small mod that Sorcha adds to Penumbra the first time you open the
  studio, filed under "Sorcha" as "Sorcha bust size" and "Sorcha height"; leave them off in your collections, Sorcha
  turns them on for your character when needed. The game changes bust size on female bodies only.
- Butt size (50 to 200, 100 is the body as made) shows under Bust size when [Customize+](https://github.com/Aether-Tools/CustomizePlus)
  is installed and your body mod has separate butt bones (IVCS-rigged bodies such as Bibo+, YAB, RUE+ or TBSE). The
  game has no butt value, so Sorcha scales those bones through a temporary Customize+ profile that adds to your own
  Customize+ profile. Sync plugins such as Lightless don't send temporary profiles, so your pairs don't see it.
- XIV Mod Archive cannot search clothing by slot, so Clothes is one list for every slot, and Piercings searches its
  gear for the word "piercing" (with any words you type). A gear card's hover and details show
  the slots its mod replaces when it names the game items, for example "Slot: Accessories" for tails made from a ring:
  wear that item to see the mod.
- Some tattoos on XIV Mod Archive are shared as loose textures (a `.png`, `.dds` or `.tex`, alone or in an archive)
  instead of a mod. Their cards work like any other: Sorcha lays the texture over your character's body skin, builds a
  mod from it and previews it, which takes about ten seconds the first time. The mod is made for the body you have at
  that moment; after changing body mod or race, remove it and click the card again.
- Hair, ear, tail and hair accessory mods made before Dawntrail look flat and grey in today's game when Penumbra
  installs them as they are. Sorcha updates their hair materials and textures the way TexTools does on import, then
  installs the updated mod, so they show as their creator made them. That adds a few seconds to the first click, up
  to about twenty for a large mod. A mod Sorcha installed before this version is updated the same way the first time
  you put it on from its card; a mod you installed by hand stays as it is.
- Character > Outfit shows every equipment slot (Head to Left ring, then Main hand and Off hand) with what you're
  wearing there. Click a slot to browse and try the game's items for that slot only; the crossed-out Nothing at the
  start of an armor or accessory slot's items empties that slot, and Keep this look keeps it empty. Beside a slot whose item takes
  dyes, a swatch per dye channel; a mod's details show two swatches beside each of its gear items, since a mod can make
  an item take dyes. A swatch opens the game's dyes; a click dyes at once. Switching items keeps the slot's dyes, and
  Keep this look keeps them too.
- Glasses, under the slots in Character > Outfit, puts on any of the game's glasses or takes them off.
- A mod's options show what it uses until you change them: each dropdown names the mod's default option, and the
  checkboxes it turns on by default show checked.
- Character > Body has Clan beside Race; changing clan keeps every choice the new clan also offers, such as your
  hairstyle.
- Body, Tattoos, Piercings and Character > Body show your character without clothes, so body shape, skin,
  tattoos and piercings are easy to see; every other part shows your clothes. The shirt icon at the top right of the list is gold while your
  clothes are on; clicking it shows or hides them on that part, and Sorcha remembers each part's choice. Only the
  view changes: a look you keep keeps your clothes, so a kept tattoo shows only where your outfit leaves skin bare.
- Tattoos' Installed tab lists the tattoos that fit the body on screen, so a tattoo made for another race or body mod
  stays out of the way. A button under the list shows those too. A tattoo that changes more than textures is always
  listed, since Sorcha can't tell which body it's for.
- Emotes lists mods that replace an emote's animation, such as dances. Previewing one plays that emote on your
  character as soon as the mod is on, and its details name the emote (for example `/harvestdance`) and offer Play again.
  For dances made for two, Add partner puts a second character on the same spot, dancing with yours. Partner
  placement, under Partner options, moves it beside you, facing you, or anywhere with Side, Forward, Up and Turn, for
  two dancing side by side or an animation that wants them apart; Sorcha keeps the placement for that mod.
  A mod's audio options start turned on. Taking the mod off or leaving Emotes brings back the standing pose. Idle pose
  mods are listed there too: previewing one plays the pose it replaces for your character's race, which its details
  name (for example `/cpose (standing pose 1)`). A mod with no file for your race plays nothing. When a mod replaces
  several emotes or poses, such as one doze pose for each partner, You play picks yours. Movement mods are not covered.
- Poses, beside Dances and emotes, lists XIV Mod Archive's poses: the `.pose` files Brio and Anamnesis save, and older
  CMTool `.cmp` files. A card's icon downloads it and poses your character with the file named for your gender and race
  (else the first); its details list the others. For a couple pose, Add partner puts a second character on the file
  named for it (else the next), where its creator placed that character beside yours (a `.cmp` does not say, so the
  partner stands beside you), and the icon on each pose's row gives that pose to the partner. Partner placement, under
  Partner options, moves the partner: Beside, Facing you, or Side, Forward, Up, Turn and Height to drag (double-click
  one to type a number). Sorcha keeps the placement for that mod, and As the files say goes back to where the files put
  the partner. Poses are made on particular characters, so hands may not meet on yours until the partner is moved or
  resized. Nothing is installed, and leaving Poses brings back the standing pose. A pose you froze in GPose before
  opening Sorcha is kept, so Sorcha does not pose your character then.
- Partner options, a fold in the details of an emote or pose with a partner, choose who the partner is. Partner looks
  like offers your character as the other gender, a copy of you with your mods, a copy of the player you targeted
  before opening Sorcha (their synced mods included), or one of your saved looks. The save icon beside a target's copy keeps it as a partner look, so you can
  pose with a friend who is offline; Saved looks marks it "For a partner", and it cannot be worn. A dancing partner is
  scaled to your height unless Partner height says "Their own height"; a posed partner's height is part of its
  placement. The partner shows or hides its clothes with yours (the shirt icon). A look kept with an older Sorcha may
  ask to be saved again before it can dress a partner with the body under its outfit.
- Drag the view to move the camera, right-drag to turn your character, and scroll to zoom. The arrow at the top right
  of the list resets the view, and the camera icon there hides the panels and chat for screenshots and
  videos until you press Escape. Your character stands in the middle of the space between the panels, moves aside when a
  mod's details open, and stands in the middle of the screen while the panels are hidden.
- Current appearance, on the left under the sections, lists the mods you are previewing, newest on top. The higher one
  wins where two mods change the same thing; take a mod off and preview it again to put it back on top. Click one to
  open its settings. Previewing a gear or hair mod also puts on the game item or hairstyle it replaces; taking the mod
  off puts back what you had before, unless you changed that slot or hairstyle since. To wear only some of a mod's
  pieces, say its boots, pick "Keep your own" at the top of each other Gear row: your gear stays in those slots.
- Some mods only recolor another mod (a texture edit for someone else's sweater, say) and show nothing on their own.
  Sorcha recognizes them from their files: their details say so and offer "Preview over" for each installed mod they
  recolor, or tell you the mod they need isn't installed. Nothing is said when that mod is already on in your
  collection or your worn look. A recolor always stays above the mod it recolors, in the studio and in a worn look,
  even when you change that mod's options, and its Gear row dyes that mod's item. A hair recolor and the hair it
  recolors can be previewed together.
- An XIV Mod Archive mod's details show the mods its description links to as cards under it (Linked mods), so a
  base mod or requirement installs and previews in one click like any other card.
- XIV Mod Archive shows NSFW mods, such as most body mods, only to a signed-in account with NSFW Content on in its
  Dashboard. The person icon at the right of the SORCHA title, top of the left column, signs you in: XIV Mod Archive logs in with
  Discord, in a window Sorcha opens (if the Discord app is open, Discord may ask you there instead). Sorcha keeps the XIV Mod Archive sign-in, checks it once each time you open the
  studio, and deletes Discord's own login data from its browser once you are done, so signing in again asks for
  Discord's login. The icon is gold while you are signed in with NSFW Content on, and the XIV Mod Archive lists then mix
  NSFW mods with the others, in the order you picked; its menu signs you out. NSFL mods are never shown.
- Keep this look asks for the look's name (named after its mods until you change it), then saves the look and wears it
  on your character, where other players using a sync plugin can see it.
  Saved looks lists your looks, each with its picture (taken when you keep it, or the first time you open Saved looks
  while wearing it), Edit, Wear, Take off, Rename and Delete. Drag a look by its name to reorder the list; a newly kept look starts at the top. `/sorcha takeoff` also takes a worn look off, and `/sorcha wear <look name>` wears a saved look without opening Sorcha, so you can put it in a game macro on your hotbar; each look's copy icon copies its command (case doesn't matter, and the start of a name is enough when only one look starts that way).
- Opening the studio while you wear a look edits that look. Current appearance shows "Editing" and its name, its mods
  are listed like any preview (take one off with its icon, click one to change its options), and a gold dot means
  changes you haven't saved. Save to [look] saves over it and keeps its name and place; Save as new look keeps it as it
  was and saves a new one under the name you give it ("[look] copy" unless you change it), which also copies a look. Ctrl+Z and the undo icons go back to the look as saved. Your character keeps
  the look as saved until you save, so Exit, Escape, or wearing or taking off a look asks before it drops your changes.
  Edit on a saved look wears it and opens the studio's parts.
- Ctrl+Z, or the arrow at the left of the bottom row, undoes your last change; the clock icon beside it undoes every
  change. Exit, Escape or `/sorcha` again closes the studio and restores everything; with a
  dropdown or a mod's details open, Escape closes that first.
- `/sorcha doctor` checks that the plugins Sorcha needs are loaded.

Wearing a look needs a Penumbra collection that dresses only your character (Collections, Your Character, or an
individual assignment). Sorcha refuses the Base collection, because that would also dress other players and NPCs.
When it refuses and you have exactly one other collection, it offers a button to assign that one to Your Character
and wear the look; that click is the only time Sorcha changes your Penumbra setup. Otherwise it lists the steps in
Penumbra: create a collection, have it inherit the one your character uses now so your mods stay, and assign it to
Your Character.

## What Sorcha changes

Previews exist only in GPose and end when you exit. A worn look uses temporary Penumbra settings and Glamourer state on
your own character, and Sorcha wears it again when you log in. Sorcha never edits the saved settings of Penumbra,
Glamourer, Brio or Chat 2, never touches your mod files, and keeps its own files in its Dalamud configuration folder.

Its only network use is XIV Mod Archive, and Heliosphere, Mega, Google Drive and Patreon for the mods whose XIV Mod
Archive page links there,
and only while the studio is open. Requests name Sorcha in their user agent,
and nothing about your character is sent. Once you sign in to XIV Mod Archive, its requests carry that sign-in, as
your browser's would.

Each page of a part's list shows 10 mods that install in one click, taken from as many pages of the site's search as
it takes (usually one or two, at most four). Those search pages are read when you open the part or page to it, plus
the next page's while you look at it. Signed in, the searches include NSFW mods, mixed with the others in the site's
own order, like its search page with NSFW set to "?". The first time a page shows a mod the site hosts no file of,
its card shows right away with a small spinner where its icon goes, while Sorcha reads that mod's page, about a second
each, to see whether it links to Heliosphere, to a Mega or Google Drive file or folder or to a public Patreon post
holding a mod package (one request to Mega's API, for Drive the folder's file list and the first byte of the chosen
file, for Patreon one read of the post, for its name and size). The card then installs in one click, or opens on the site; Sorcha
remembers the answer until the mod is updated and leaves the second kind out of later visits. A page where the site had no one-click mod shows the mods it left out
instead, which open on the site. Clicking a card reads that mod's page once for its details and file, and its download
icon downloads the mod. For a mod on Heliosphere, Sorcha opens the mod's Heliosphere page in its browser and lets
Heliosphere's own website build the `.pmp`, as its "Download as PMP" button does; only one version is built, the
mod's first variant (other variants, such as add-ons, are not offered yet). For a mod on Mega, Sorcha downloads the
file and decrypts it with the key in the creator's link, and keeps it only if it matches the check that key holds; a
Mega folder with several modpacks (one per face sculpt or body, say) becomes one card whose versions you pick from.
Mega limits free downloads per connection; when that limit is reached, the card says so. For a mod on Google Drive,
Sorcha downloads the file the way a browser's "Download anyway" button does; a Drive folder with several modpacks
becomes one card with versions too, its size shown only once downloaded. When Drive will not hand a file over (a
popular file can hit Drive's download limit), the card says so. For a mod on Patreon, Sorcha downloads the post's
attachment the way its download link does, without signing in, so only posts every visitor may download count; a
members-only post opens on the site. Card pictures come from the
site's picture server, the next page's ahead of time. Requests go only to `www.xivmodarchive.com`
and `static.xivmodarchive.com`, only while a Heliosphere mod is built to `heliosphere.app` and `data.heliosphere.app`
(never to Heliosphere's own plugin), for a mod on Mega to Mega's API `g.api.mega.co.nz` and its file servers under
`userstorage.mega.co.nz`, for a mod on Drive to `drive.google.com` (folder lists) and `drive.usercontent.google.com`
(files), for a mod on Patreon to `www.patreon.com` (the post) and Patreon's file servers under `patreonusercontent.com`,
and, only while the sign-in window is open, to Discord's login and the hCaptcha
check it may show. The site checks visitors with Cloudflare, so Sorcha loads its pages and files in a small
Edge WebView2 browser inside the game, with its own cookies kept in Sorcha's folder. If the site asks for a check, a
small window opens for you to answer it.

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

Sorcha builds with the .NET 10 SDK against the API assemblies of the Brio, Glamourer and Penumbra plugins installed in
Dalamud, so those plugins must be installed. `tools\Invoke-SorchaValidation.ps1` runs the formatting check, the offline
self-checks and the Release build; with `-Live` it also runs the in-game tests (`tools\Invoke-SorchaHarness.ps1`, which
sends `/sorcha test` commands through Chat 2's local web interface).
