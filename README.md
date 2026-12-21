# Lethal Company - Server Sanity Mod

## Authors

* Zachary A. Coon - Design, Engineering, Testing, Build Scripts and Form
* Anthropic Claude - Coding

## Screenshot

[!Menu](menu.jpg)

## Features

Most features are only available while hosting.

* Replaces the Escape Menu - Makes options more accessible and allows for improves ux.
* Recent Players
  * View players you've recently played with.
  * Manage volume, notes, bans.
* Quality of Life
  * Lobby
    * Allow players to join in orbit.
    * Manage Lobby Visiblity
    * Filter Players allowed to join with a Ban List  
  * Furniture Positions
    * Save / Load / Auto Load your favorite furniture positions.
    * Filter players allowed to move furniture with an Allow List.
    * Temporarily allow overlapping furniture more.
  * Auto-Suit - Automatically suit up in order of preference.
  * Spray Paint Color Choice - Allows the user to select spray paint color.
* Anti-Griefing
  * Reset the day immediately. - Take off and loop the day.
  * Cancel vote to leave. - To counter people dying and voting immediately.
  * Return company void items to ship. - To counter dropping items off map.
  * Save Backups - Keeps 10 previous saves, restore from main menu.
* Anti-Cheat - Checks almost all client actions to look for odd behaviors.
  * Log detections.
  * Block some cheats entirely.
  * Auto-Kick on detection.
  * Auto-Ban on detection.
  * Allow item sorting/teleporting in orbit.
  * Allow item sorting/teleporting at company.
* Mod List - View installed mods and their versions for easy verification.

* Passive Features
  * Displays in game clock while dead and spectating.
  * Fixes push to talk icon not working properly while dead.


## Known limitations

* Spray paint color is determined by the current moon seed at delivery.
* Resetting the day ignores bought furniture and subtracts their credits.
* If voting is canceled, players will be unable to vote again that day.

## Dependencies
Needs the [Menu Framework](https://github.com/ZacharyACoon/LethalCompany-Mod-MenuFramework) mod installed in the game.

## Build Instructions

The mod version comes from git tags: a commit tagged `v1.2.3` builds as 1.2.3, later commits as 1.2.4-dev. It's used in the DLL file name. Pushing a `v1.2.3` tag to GitHub publishes a release with the DLL and Thunderstore zip.

* `docker-build-bepinex-mod.ps1` builds into `build\`:
  * `build\bepinex\mod_zacharyacoon_server-sanity_v{version}_{first 8 hex of the sha256}.dll`
  * `build\thunderstore.io\lethalcompany_zacharyacoon_serversanity_v{version}_{hash}.zip`
* `docker-build-bepinex-mod-and-install.ps1` builds, then copies the DLL into `<game>\BepInEx\plugins\` (pass `-GameDir` if the game isn't in the default Steam folder).
