---
description: How to install VPE
---

# Installing VPE

## Unity

In order to start creating or modifying tables with VPE, the first thing you'll need to do is install [Unity](https://unity3d.com/get-unity/download). You will need a Unity developer account, which is free.

> [!NOTE]
> As long as you don't use Unity for a game that makes $200K or more in revenue or funding a year, the free [Personal](https://store.unity.com/compare-plans) plan is sufficient for you.

Unity uses an application called *Unity Hub* to update itself, create new projects and provide quick access to them. The install process is straight-forward and documented [here](https://docs.unity3d.com/Manual/GettingStartedInstallingHub.html) if you run into troubles.

VPE's packages need **Unity 6.7**, version 6000.7.0f1 or newer.

You can leave all the other options unchecked during install.

Once Unity is downloaded and installed, you're ready to create a new VPE project. Click on *New Project*, be sure to have selected the 6.7 version at the top, and you'll see the following choices:

![New Unity Project](unity-create-new-project.png)

The relevant options for VPE are:

- **Universal 3D** - Unity's [URP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@8.2/manual/index.html) is aimed at mobile and low-end platforms.
- **High Definition 3D** - Unity's [HDRP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@12.0/manual/index.html) used for high-end platforms.

We recommend using HDRP. It's what we're using when developing and should be the most stable pipeline. Alternatively if you're on a laptop don't have a beefy GPU, use the URP. The built-in renderer is legacy not recommended.

Next, enter a project name and a location for your project. Clicking *Create project* launches the Unity editor, pulls in all the dependencies for the new project, and compiles them. This will take a few minutes.

### HDRP Setup

Once the editor has opened you can click away the HDRP Wizard that opens. You should now see an empty scene:

![HDRP Empty Scene](unity-hdrp-empty-scene.png)

Click on *File -> New Scene* and select the *Basic Indoors (HDRP)* template. Save it in your *Assets/Scenes* folder as `MyTable.unity`.

In this scene, there are already some objects we don't need. In the [Hierarchy](https://docs.unity3d.com/Manual/Hierarchy.html), select the *Geometry* game object and delete it by pressing `DEL`. Your scene should now look like this:

![MyTable Scene](unity-hdrp-test-scene.png)

Hit *Ctrl+S* to save your scene.

## VPE Package

Now that you have your project and scene set up, let's bring in the VPE libraries. VPE ships as a package that you can install using the [Package Manager](https://docs.unity3d.com/Manual/Packages.html) inside of Unity directly. However, since Unity's package registry is only used for official Unity content, we need to add our own registry first.

To do that, go to *Edit -> Project Settings*, and select the *Package Manager* panel on the left. Under *Scoped Registries*, add the following:

- Name: `Visual Pinball Engine`
- URL: `https://registry.visualpinball.org/`
- Scope(s): `org.visualpinball`
- Scope(s): `com.bartofzo`

Also check *Enable Pre-release Packages* (and confirm), as well as *Show dependencies*. In Unity 6.7, Unity's default Package Manager security policy blocks validly signed packages from external organizations, so under *Package Manager -> Security -> Advanced* select *Valid Signatures* and click *Apply*, then choose *Install Anyway* if Unity prompts when installing VPE. Your settings page should now look like this:

<img alt="Scoped Registry" width="916" src="unity-scoped-registry.png" />

Hit *Save* and close the window. Now you'll add VPE's HDRP package, which will automatically pull in the core package and the assets package.

Open the package manager by clicking on *Window -> Package Management -> Package Manager*. Then click on the "plus" icon on the top left corner of the window, and choose *Install package by name...*.

<p><img alt="Package Manager" width="237" src="unity-package-manager.png"/></p>

There, enter `org.visualpinball.engine.unity.hdrp` and click *Install*. This will take a moment as Unity downloads and compiles all of VPE's dependencies and parses all the assets that we ship in our library.

When complete, you should now have a *Pinball* menu in the editor, and you should see the following new packages in the package manager (version numbers will vary):

<p><img alt="Unity Input System Warning" width="907" src="unity-packages-after-installation.png" /></p>

## PinMAME Package

What you've installed so far lets you build and play a table, but it doesn't include PinMAME, the emulator that runs the ROM of an existing game. If your table is driven by a ROM, or if you open somebody else's table that is, your project also needs VPE's PinMAME package. It's a separate package that neither the HDRP nor the URP package pulls in.

You install it the same way: In the package manager, click on the "plus" icon, choose *Install package by name...*, enter `org.visualpinball.engine.pinmame` and click *Install*. The scoped registry you've added above already covers it.

Install it before you open or import a table that uses PinMAME. The [PinMAME setup](xref:pinmame_setup) then explains where to set the folder containing your ROMs, and how to add PinMAME to a table of your own.

> [!NOTE]
> The other gamelogic engines described under [Plugins](xref:plugins_index) come as separate packages as well.

Now that VPE is installed let's [import a table](xref:setup-running-vpe)!
