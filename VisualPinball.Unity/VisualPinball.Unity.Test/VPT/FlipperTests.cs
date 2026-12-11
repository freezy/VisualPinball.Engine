// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.IO;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Test.Test;
using VisualPinball.Engine.Test.VPT.Flipper;
using VisualPinball.Engine.VPT.Table;
using VisualPinball.Unity.Editor;

namespace VisualPinball.Unity.Test
{
	public class FlipperTests
	{
		[Test]
		public void ShouldWriteImportedFlipperData()
		{
			const string tmpFileName = "ShouldWriteFlipperData.vpx";
			var go = VpxImportEngine.ImportIntoScene(VpxPath.Flipper, options: ConvertOptions.SkipNone);
			var ta = go.GetComponent<TableComponent>();
			ta.TableContainer.Export(tmpFileName);

			var writtenTable = FileTableContainer.Load(tmpFileName);
			FlipperDataTests.ValidateFlipper(writtenTable.Flipper("FatFlipper").Data);

			File.Delete(tmpFileName);
			Object.DestroyImmediate(go);
		}

		[Test]
		public void ShouldInterpolateFlipperCorrectionEnvelopeAcrossAllIntervals()
		{
			var state = new FlipperCorrectionState(
				isEnabled: true,
				flipperItemId: 1,
				timeDelayMs: 100,
				polarities: new[] { new float2(0f, 0f), new float2(0.5f, 10f), new float2(1f, 30f) },
				velocities: new[] { new float2(0f, 1f), new float2(1f, 0.5f) },
				allocator: Allocator.Temp
			);
			try {
				Assert.That(FlipperCorrection.LinearEnvelopeEven(-0.5f, state.Polarities), Is.EqualTo(0f).Within(0.001f));
				Assert.That(FlipperCorrection.LinearEnvelopeEven(0.25f, state.Polarities), Is.EqualTo(5f).Within(0.001f));
				Assert.That(FlipperCorrection.LinearEnvelopeEven(0.75f, state.Polarities), Is.EqualTo(20f).Within(0.001f));
				Assert.That(FlipperCorrection.LinearEnvelopeEven(1.5f, state.Polarities), Is.EqualTo(30f).Within(0.001f));
				Assert.That(FlipperCorrection.LinearEnvelopeEven(0.5f, state.Velocities), Is.EqualTo(0.75f).Within(0.001f));
			} finally {
				state.Dispose();
			}
		}

		[Test]
		public void ShouldDiscretizeFlipperCorrectionCurveIncludingFinalEndpoint()
		{
			var curve = AnimationCurve.Linear(0.01f, 0.25f, 1f, 0.9f);
			var samples = new float2[257];
			FlipperComponent.Discretize(curve, samples);

			Assert.That(samples[0].x, Is.EqualTo(0.01f).Within(0.0001f));
			Assert.That(samples[0].y, Is.EqualTo(0.25f).Within(0.0001f));
			Assert.That(samples[256].x, Is.EqualTo(1f).Within(0.0001f));
			Assert.That(samples[256].y, Is.EqualTo(0.9f).Within(0.0001f));
		}
	}
}
