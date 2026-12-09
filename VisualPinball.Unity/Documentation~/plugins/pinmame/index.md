---
uid: pinmame_index
title: PinMAME
description: Visual Pinball Engine integration with PinMAME.
---

<img alt="PinMAME Logo" width="300" src="pinmame-logo.png" />

# PinMAME

VPE integrates with PinMAME using a .NET wrapper called [pinmame-dotnet](https://github.com/vpinball/pinmame-dotnet), which under the hood uses a cross-platform build called `libpinmame`.

PinMAME support comes as its own package, `org.visualpinball.engine.pinmame`, which you add to your project in addition to VPE itself. The [setup page](xref:pinmame_setup) explains how to install it, how to add PinMAME to a table, and where to set the folder containing your ROMs.