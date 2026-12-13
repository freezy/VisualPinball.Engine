// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

using System;
using System.Collections.Generic;

namespace VisualPinball.Plugins
{
	/// <summary>
	/// Tells the number a gamelogic engine drives a mapping by, for a mapping whose id is not a number.
	/// </summary>
	/// <param name="kind">What the mapping is: <see cref="PluginGameOutputKind.Switch"/>, <see cref="PluginGameOutputKind.Coil"/>,
	/// <see cref="PluginGameOutputKind.Lamp"/> or <see cref="PluginGameOutputKind.Gi"/>.</param>
	/// <param name="id">The mapping's id as the table stores it, such as <c>c_flipper_lower_right</c>.</param>
	/// <param name="number">The number the engine drives the mapping by, such as solenoid 46.</param>
	/// <returns>Whether the engine drives the mapping by a number.</returns>
	public delegate bool MappingNumberLookup(PluginGameOutputKind kind, string id, out int number);

	/// <summary>
	/// Reads, from one component's serialized data inside a table package, the numbers its gamelogic engine drives the table's
	/// mappings by where their ids are not numbers, without loading the table.
	/// </summary>
	/// <remarks>
	/// Most tables map switches, coils and lamps by the numbers their gamelogic engine uses, but an engine may also accept names,
	/// such as the flipper coils older PinMAME tables name <c>c_flipper_lower_left</c> and <c>c_flipper_lower_right</c>. A plugin
	/// that follows a game by numbers, such as DOF with the configuration's solenoid numbers, reads them through
	/// <c>PackagedGameInformation.ReadMappingNumbersAsync</c> to tell which numbers the table drives.
	/// <para>
	/// Like an <see cref="IPackagedGameIdentityReader"/>, a reader must only parse the payload: it runs on a worker thread for
	/// packages that may never be played.
	/// </para>
	/// </remarks>
	public interface IPackagedMappingNumberReader
	{
		/// <summary>
		/// Name of the component type whose payloads this reader understands, as stored in the package, such as
		/// <c>PinMameGamelogicEngine</c>. Used as the registry key, so it must be unique.
		/// </summary>
		string ComponentType { get; }

		/// <summary>
		/// Reads how the engine of one serialized component numbers the mappings it knows by name, or returns null when it
		/// knows none. Called on a worker thread; must not touch Unity.
		/// </summary>
		/// <param name="payload">The component's raw serialized data, borrowed for the duration of the call.</param>
		MappingNumberLookup? Read(ReadOnlyMemory<byte> payload);
	}

	/// <summary>
	/// Registry of <see cref="IPackagedMappingNumberReader"/>s, keyed by component type.
	/// </summary>
	/// <remarks>
	/// Integration packages register their reader once at startup, typically from a
	/// <c>[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]</c> method. The registry is not
	/// thread-safe: register on the main thread before packages are read.
	/// </remarks>
	public static class PackagedMappingNumberReaders
	{
		private static readonly Dictionary<string, IPackagedMappingNumberReader> Readers = new Dictionary<string, IPackagedMappingNumberReader>(StringComparer.Ordinal);

		/// <summary>
		/// Removes all registered readers. The host calls this when the scripting domain starts, so readers registered by a
		/// previous play session in the editor do not linger; plugins have no reason to call it.
		/// </summary>
		public static void Reset() => Readers.Clear();

		/// <summary>Adds a reader for its <see cref="IPackagedMappingNumberReader.ComponentType"/>.</summary>
		/// <exception cref="ArgumentException">A reader for the same component type is already registered.</exception>
		public static void Register(IPackagedMappingNumberReader reader) => Readers.Add(reader.ComponentType, reader);

		/// <summary>Returns the reader for a component type, or null when no integration registered one.</summary>
		/// <param name="componentType">The component type name as stored in the package.</param>
		public static IPackagedMappingNumberReader? Find(string componentType) => Readers.TryGetValue(componentType, out var reader) ? reader : null;
	}
}
