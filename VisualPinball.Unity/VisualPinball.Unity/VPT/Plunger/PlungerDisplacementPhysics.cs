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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;

namespace VisualPinball.Unity
{
	internal static class PlungerDisplacementPhysics
	{
		internal static void UpdateDisplacement(int itemId, ref PlungerMovementState movement, ref PlungerCollider collider,
			in PlungerStaticState staticState, float dTime, ref NativeQueue<EventData>.ParallelWriter events, bool physicalRod = false)
		{
			// figure the travel distance
			var dx = dTime * (physicalRod ? 0.5f * (movement.StartSpeed + movement.Speed) : movement.Speed);

			// figure the position change
			movement.Position += dx;
			if (physicalRod) UnifiedPlunger.ApplyStops(ref movement, in staticState, dTime);

			// apply the travel limit
			if (movement.Position < movement.TravelLimit) {
				movement.Position = movement.TravelLimit;
			}

			// if we're in firing mode and we've crossed the bounce position, reverse course
			var relPos = (movement.Position - staticState.FrameEnd) / staticState.FrameLen;
			var bouncePos = staticState.RestPosition + movement.FireBounce;
			if (!physicalRod && movement.FireTimer != 0 && dTime != 0.0f &&
			    (movement.FireSpeed < 0.0f ? relPos <= bouncePos : relPos >= bouncePos))
			{
				// stop at the bounce position
				movement.Position = staticState.FrameEnd + bouncePos * staticState.FrameLen;

				// reverse course at reduced speed
				movement.FireSpeed = -movement.FireSpeed * 0.4f;

				// figure the new bounce as a fraction of the previous bounce
				movement.FireBounce *= -0.4f;
			}

			// apply the travel limit (again)
			if (movement.Position < movement.TravelLimit) {
				movement.Position = movement.TravelLimit;
			}

			// limit motion to the valid range
			if (dTime != 0.0f) {

				if (movement.Position < staticState.FrameEnd) {
					movement.Speed = 0.0f;
					movement.Position = staticState.FrameEnd;

				} else if (movement.Position > staticState.FrameStart) {
					movement.Speed = 0.0f;
					movement.Position = staticState.FrameStart;
				}

				// apply the travel limit (yet again)
				if (movement.Position < movement.TravelLimit) {
					movement.Position = movement.TravelLimit;
				}
			}

			// the travel limit applies to one displacement update only - reset it
			movement.TravelLimit = staticState.FrameEnd;

			// fire an Start/End of Stroke events, as appropriate
			var end = physicalRod ? UnifiedPlunger.Stop(in staticState, -1) : staticState.FrameEnd;
			var start = physicalRod ? UnifiedPlunger.Stop(in staticState, 1) : staticState.FrameStart;
			var strokeEventLimit = (physicalRod ? start - end : staticState.FrameLen) / 50.0f;
			var strokeEventHysteresis = strokeEventLimit * 2.0f;
			if (movement.StrokeEventsArmed && movement.Position + dx > start - strokeEventLimit) {
				events.Enqueue(new EventData(EventId.LimitEventsBos, itemId, math.abs(movement.Speed)));
				movement.StrokeEventsArmed = false;

			} else if (movement.StrokeEventsArmed && movement.Position + dx < end + strokeEventLimit) {
				events.Enqueue(new EventData(EventId.LimitEventsEos, itemId, math.abs(movement.Speed)));
				movement.StrokeEventsArmed = false;

			} else if (movement.Position > end + strokeEventHysteresis && movement.Position < start - strokeEventHysteresis) {
				// away from the limits - arm the stroke events
				movement.StrokeEventsArmed = true;
			}

			// update the display
			UpdateCollider(movement.Position, ref collider);
		}

		internal static void UpdateCollider(float len, ref PlungerCollider collider)
		{
			var yPos = collider.PosY + len;

			collider.LineSegSide0.V1y = yPos;
			collider.LineSegSide1.V2y = yPos;

			collider.LineSegEnd.V2y = yPos;
			collider.LineSegEnd.V1y = yPos; // + 0.0001f;

			collider.JointEnd0.XyY = yPos;
			collider.JointEnd1.XyY = yPos; // + 0.0001f;

			collider.LineSegSide0.CalcNormal();
			collider.LineSegSide1.CalcNormal();
			collider.LineSegEnd.CalcNormal();
		}
	}
}
