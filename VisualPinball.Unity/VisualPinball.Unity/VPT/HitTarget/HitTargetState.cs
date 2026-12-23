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
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal struct HitTargetState
	{
		internal readonly int AnimatedItemId;
		internal HitTargetStaticData Static;
		internal UnifiedBlade Blade;
		internal HitTargetAnimationData Animation;

		public HitTargetState(int animatedItemId, HitTargetStaticData @static, HitTargetAnimationData animation)
		{
			AnimatedItemId = animatedItemId;
			Static = @static;
			Blade = default;
			Animation = animation;
		}
	}

	// StandupFace::Part. One massless slide shared by every ball on this
	// target. The plastic patch and the steel blade store energy separately.
	internal struct UnifiedBlade
	{
		// 3EI/L³, 3/8" wide, 0.020" thick, 1 5/8" free length.
		internal const double Spring = 200e9 * (0.375 * 0.0254) * (0.020 * 0.020 * 0.020) / (4 * 1.625 * 1.625 * 1.625);
		internal float3 Axis;
		internal double Position, Rate;
		internal bool Ready => math.any(Axis != 0);

		internal UnifiedBlade(float rotation)
		{
			math.sincos(math.radians(rotation), out var s, out var c);
			Axis = new float3(s, -c, 0);
			Position = Rate = 0;
		}

		internal void Expand(ref Aabb box)
		{
			// StandupFace::Engine::Reach uses an 8 m/s ball.
			var sweep = math.abs(Axis.xy) * (float)(8 * math.sqrt(Mass / Spring) / Length);
			box.Left -= sweep.x;
			box.Right += sweep.x;
			box.Top -= sweep.y;
			box.Bottom += sweep.y;
		}

		internal void Accept(double end, double h)
		{
			Rate = 0.5 * end;
			Position += h * Rate;
		}
	}
}
