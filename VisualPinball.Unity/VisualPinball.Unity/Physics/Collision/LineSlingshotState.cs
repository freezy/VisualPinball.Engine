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

using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>Symmetric, piecewise-linear kick angles in VPX playfield coordinates.</summary>
	[System.Serializable]
	public struct SlingshotAngleCorrection
	{
		public bool Enabled;
		[Tooltip("Angle magnitudes in degrees at the ends, shoulders and peaks of the span.")]
		[Range(0, 90)] public float EndAngle;
		[Range(0, 90)] public float ShoulderAngle;
		[Range(0, 90)] public float PeakAngle;
		[Tooltip("Distance from either end as a fraction of the whole span.")]
		[Range(0.001f, 0.498f)] public float ShoulderPosition;
		[Range(0.002f, 0.499f)] public float PeakPosition;

		public static SlingshotAngleCorrection Default => new() {
			Enabled = true, EndAngle = 3, ShoulderAngle = 5, PeakAngle = 30,
			ShoulderPosition = 0.3f, PeakPosition = 0.4f,
		};

		internal readonly float Angle(float2 ball, float2 a, float2 b)
		{
			var delta = b - a;
			var lengthSq = math.lengthsq(delta);
			if (!Enabled || lengthSq < 1e-10f) {
				return 0;
			}

			// V2 to V1 runs left to right on the usual lower pair and keeps
			// the kick directed toward the nearer end on rotated slingshots.
			// Project away the normal offset so ball radius cannot move a hit across the midpoint.
			var t = math.dot(ball - a, delta) / lengthSq;
			var x = math.max(0f, math.min(t, 1f - t));
			var shoulder = math.clamp(ShoulderPosition, 0.001f, 0.498f);
			var peak = math.clamp(PeakPosition, shoulder + 0.001f, 0.499f);
			var angle = x < shoulder ? math.lerp(EndAngle, ShoulderAngle, x / shoulder)
				: x < peak ? math.lerp(ShoulderAngle, PeakAngle, (x - shoulder) / (peak - shoulder))
				: math.lerp(PeakAngle, 0f, (x - peak) / (0.5f - peak));
			return t < 0.5f ? -angle : angle;
		}

		internal readonly void Apply(ref BallState ball, float2 a, float2 b, float2 normal, float2 surfaceVelocity, float3x3 toPlayfield)
		{
			// Project in the same space as the kick, including for scaled diagonal walls.
			var center = math.mul(toPlayfield, ball.Position).xy;
			var start = math.mul(toPlayfield, new float3(a, 0f)).xy;
			var end = math.mul(toPlayfield, new float3(b, 0f)).xy;
			var angle = Angle(center, start, end);
			if (angle != 0f && math.isfinite(angle)) {
				// Kinematic colliders resolve in local space. Rotate in the playfield
				// so non-uniform scale cannot change speed or vertical motion.
				// A reflection reverses the handedness of the local edge and its
				// normal in XY. A Z-only reflection does not change kick direction.
				if (math.cross(toPlayfield.c0, toPlayfield.c1).z < 0f) {
					angle = -angle;
				}
				var velocity = math.mul(toPlayfield, ball.Velocity);
				velocity.xy = math.mul(float2x2.Rotate(math.radians(angle)), velocity.xy);
				var rotated = math.mul(math.inverse(toPlayfield), velocity);
				// Keep the original rebound if a glancing kick would turn back into the wall.
				if (math.dot(rotated.xy - surfaceVelocity, normal) > 0f) {
					ball.Velocity = rotated;
				}
			}
		}
	}

	internal struct LineSlingshotState
	{
		public bool IsDisabled;
		public float Threshold;
		public SlingshotAngleCorrection AngleCorrection;
	}
}
