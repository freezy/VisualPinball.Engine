#ifndef VPE_DISPLAY_EMISSION_INCLUDED
#define VPE_DISPLAY_EMISSION_INCLUDED

// What a lit dot or segment gives off, in both pipelines: Shader Graph's own Emission node only exists in HDRP.
// The exposure weight says how much of it follows the camera's exposure; the rest looks the same at any.
void DisplayEmission_float(float3 Color, float Intensity, float ExposureWeight, out float3 Emission)
{
	float3 emission = Color * Intensity;
#if defined(SHADERGRAPH_PREVIEW)
	Emission = emission;
#elif defined(UNIVERSAL_PIPELINE_CORE_INCLUDED)
	// URP has no exposure: this is what the reference one makes of a nit (UrpPhysicalUnits.EmissiveScale).
	Emission = emission * lerp(1.0, 0.0112, ExposureWeight);
#else
	Emission = lerp(emission * GetInverseCurrentExposureMultiplier(), emission, ExposureWeight);
#endif
}

void DisplayEmission_half(half3 Color, half Intensity, half ExposureWeight, out half3 Emission)
{
	float3 emission;
	DisplayEmission_float(Color, Intensity, ExposureWeight, emission);
	Emission = emission;
}

#endif
