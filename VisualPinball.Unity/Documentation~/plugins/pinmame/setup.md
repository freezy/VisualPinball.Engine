---
uid: pinmame_setup
title: PinMAME Setup
description: How to install the PinMAME package, add PinMAME to a table and set the ROM folder.
---

# Setup

PinMAME is not part of VPE's core package or its render pipeline packages. A project with a ROM-driven table needs the PinMAME package, and the editor needs to know where your ROMs are. This page goes through both.

## Install the Package

> [!NOTE]
> You will need to have our scoped registry added in order for Unity to find the PinMAME package. How to do this is documented in the [general setup section](../../creators-guide/setup/installing-vpe.md#vpe-package).

In Unity, open the package manager by clicking on *Window -> Package Management -> Package Manager*. Then click on the "plus" icon on the top left corner of the window, and choose *Install package by name...*.

<p><img alt="Package Manager" width="237" src="../../creators-guide/setup/unity-package-manager.png"/></p>

There, enter `org.visualpinball.engine.pinmame` and click *Install*.

Install the package before you open or import a table that uses PinMAME:

- If you open a scene with such a table in a project without the package, Unity cannot load the table's gamelogic engine and shows it as a missing script on the table until the package is installed.
- If you import such a table from a `.vpe` file without the package, the import skips the PinMAME component, since it doesn't know it. Install the package, remove the incomplete table from your scene and import it again.

## Tables That Already Use PinMAME

If you've opened a table that somebody else has set up with PinMAME, for example a table project you've downloaded, there is nothing to add to it. All that's left to do is to [set the ROM folder](#set-the-rom-folder) on your computer. Don't click on *Populate Hardware* or *Create Displays* in this case, because they rebuild the mappings and the displays of the table.

## Add PinMAME to Your Table

PinMAME is a [gamelogic engine](xref:gamelogic_engine), which you add as a component to your table. In the hierarchy, select the root node of your table, where you most likely still have the default gamelogic engine that the import added. If that's the case, remove it by clicking on the three dots and choosing *Remove Component*.

Then, still in the inspector, click on *Add Component -> Pinball -> Gamelogic Engine -> PinMAME*. In the component you've just added:

1. Under *Game*, search for your machine. The list of games is downloaded from [games.visualpinball.org](https://games.visualpinball.org) and cached in your project's `Library` folder.
2. Under *ROM*, the game's default ROM is now selected. Choose another revision if that's not the one you want to run.
3. Click on *Populate Hardware*. This fills the [Switch Manager](xref:switch_manager), the [Coil Manager](xref:coil_manager) and the [Lamp Manager](xref:lamp_manager) with the switches, coils and lamps of the game. It replaces the switch, coil and lamp mappings your table had before, as well as the dynamic wires of the [Wire Manager](xref:wire_manager), so you'll be asked to confirm. VPE links what it can match to the elements on your playfield, and you link the rest in the managers.

## Set the ROM Folder

VPE doesn't come with any ROMs. PinMAME usually loads a ROM from a zip file named after the ROM, i.e. `<rom>.zip`, and looks for it in the ROM folder. Some ROMs that are clones of another one also need files from the zip file of their parent ROM, which then has to be in the folder too. You set this folder in the *ROM Folder* box of the PinMAME component, below the game and ROM selection:

- Enter the path into *ROM Folder*, or click on the *...* button next to it and choose the folder. You can enter multiple folders by separating them with `;`.
- If you leave it empty, VPE uses the ROM folder that Visual PinMAME is configured with on your computer (Windows only), and the inspector shows which folder that is.
- If you leave it empty and there is no Visual PinMAME folder to use, the inspector asks you to set the folder. PinMAME then only looks in the `roms` folder of VPE's own PinMAME data, which on Windows is `%LOCALAPPDATA%\Visual Pinball Engine\PinMAME\roms`.
- When a folder is set or Visual PinMAME's is used, the inspector shows a warning if it doesn't contain the `<rom>.zip` of the selected ROM.

The ROM folder is used when you play in the editor, and by the *Create Displays* button below. It's a preference of the Unity editor that is saved for your user on your computer and not in the project, and it's the same for all projects and tables. So a table project that you get from somebody else doesn't come with a ROM folder: Unless your ROMs are in a folder that VPE uses on its own, you'll have to set it once on your computer.

If your table was already set up with PinMAME, that's all there is to do. Enter play mode, and PinMAME starts the ROM.

## Create the Displays

If you're setting up PinMAME for a new table, the last step is to create its displays. With the ROM in place, click on *Create Displays*. VPE asks the ROM which displays the game has and adds them to your scene, as a dot matrix display or as segment displays. If your scene already has displays, they are re-positioned, and those the game doesn't have are removed, so you'll be asked to confirm. Displays in general are described in the [Displays](xref:displays) section of the manual.

You can now enter play mode, and PinMAME will start the ROM.
