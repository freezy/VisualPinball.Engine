// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

// Renders one face of a cubemap's mip as another cubemap seen turned: every texel takes the source's
// sample in the direction it stands for, turned back. Pipeline-neutral, see VpeCubemapRotation.
Shader "Hidden/VisualPinball/CubemapRotation"
{
	Properties { _Source ("Source", Cube) = "black" {} }
	SubShader
	{
		Cull Off ZWrite Off ZTest Always
		Pass
		{
			CGPROGRAM
			#pragma vertex vert_img
			#pragma fragment frag
			#include "UnityCG.cginc"
			UNITY_DECLARE_TEXCUBE(_Source);
			float4x4 _Inverse;
			float _Face, _Lod, _FlipV;

			// The direction a texel of a face stands for, from its coordinates on the face (-1..1, t growing
			// away from the face's first row), by the cube addressing Direct3D, OpenGL, Vulkan and Metal share.
			float3 Direction(float face, float s, float t)
			{
				if (face < 0.5) return float3(1, -t, -s);
				if (face < 1.5) return float3(-1, -t, s);
				if (face < 2.5) return float3(s, 1, t);
				if (face < 3.5) return float3(s, -1, -t);
				if (face < 4.5) return float3(s, -t, 1);
				return float3(-s, -t, -1);
			}

			float4 frag(v2f_img input) : SV_Target
			{
				float2 uv = input.uv;
				if (_FlipV > 0.5) uv.y = 1 - uv.y;
				float3 direction = normalize(Direction(_Face, uv.x * 2 - 1, uv.y * 2 - 1));
				float3 source = mul((float3x3)_Inverse, direction);
				return float4(UNITY_SAMPLE_TEXCUBE_LOD(_Source, source, _Lod).rgb, 1);
			}
			ENDCG
		}
	}
}
