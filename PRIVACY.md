# Sprint Engine: privacy policy

Last changed: 25 December 2026

Sprint Engine is a Minecraft launcher. It has no analytics, no ads network and no tracking. It never sends your files,
your logs or a list of your programs to anyone.

## What stays on your PC

Settings, accounts and logs are saved in %AppData%\PvPPractice. The game is in the PvPPracticeData folder.
(Both folders keep the launcher's old name, PvP Practice.)
Sign-in data for Microsoft and for the PvP Practice website is saved there too, only so you stay signed in.
"Create report" in Settings only makes a zip file on your PC, with the logs of the launcher and of the last game. Nothing
is uploaded. Your accounts' player names, e-mail addresses and sign-ins and the game's chat are taken out of it, but it
can still show other things, like folder names, other players' names or the servers you joined.
Look at it before you share it.

## What the launcher connects to

Like any website, each of these services sees your IP address. They also get:

- pvp-practice.pages.dev and pvp-practice-api.protonsir.workers.dev (PvP Practice, hosted by Cloudflare):
  the leaderboard, and your player name to look up your rank.
- GitHub (github.com): the check for a new version of the launcher and of the modpack, and their download. The launcher looks when it starts
  and every 4 hours while it is open. A new version is downloaded in the background and installed at the next start.
- Mojang and Microsoft: the download of Minecraft and Java, and your sign-in if you add a Microsoft account.
- Fabric (fabricmc.net): the download of the Fabric loader.
- Modrinth (modrinth.com): the download of the modpack's mods, and what you type in the mod search.
- Mojang (api.minecraftservices.com, sessionserver.mojang.com, textures.minecraft.net): player names, to show and use their skins.
- mc-heads.net: player names, to show their heads.
- capes.dev: a player name, only when you search for a cape.
- Google Fonts (fonts.googleapis.com, fonts.gstatic.com): the fonts of the launcher's pages.

The Play page also has one partner banner. It is part of the launcher, so nothing is loaded from the partner and nobody
counts your views. Its link opens in your browser only when you click it.

## Linking a Google account (optional)

The launcher works without it. If you press "Link Google", your browser opens the PvP Practice website, and you sign in
with Google there. The launcher never sees your Google password. It saves your e-mail address, to show which account is
linked, and a sign-in key for the website. The website saves your Google account ID, name and linked player, to keep
your rank and friends. "Unlink" removes the link from the launcher.

## The game

The launcher starts Minecraft with the PvP Practice mod, which is a separate program. If you link the game to the
website, the mod sends the results of your ranked matches there for the leaderboard.

## Policies of the other services

- Microsoft and Mojang: https://privacy.microsoft.com/privacystatement
- Google: https://policies.google.com/privacy
- GitHub: https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement
- Cloudflare: https://www.cloudflare.com/privacypolicy/
- Modrinth: https://modrinth.com/legal/privacy

## Questions, or delete your website data

Open an issue: https://github.com/ProtonSir/sprint-engine/issues
Issues are public, so do not write your e-mail address there.
