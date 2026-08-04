using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// How the ground falls from the city to the sea bed, as a function of one reading: how far inland a place is, with the
/// shoreline at zero. Everything the coast is shaped by lives here, so the mesh only has to ask for a height.
///
/// The waterline is not a setting. It is wherever the profile happens to cross <see cref="WaterLevel"/>, which means the
/// visible width of the sand is a consequence of <see cref="Shore"/> rather than a number that can disagree with it: a
/// curve that leaves the land slowly gives a wide flat beach, one that drops away gives a bank.
/// </summary>
public readonly struct RoadCoastProfile
{
	/// <summary>The height the ground settles at inland — the plane fitted through the roads' own outline.</summary>
	public RoadBlockPlane Land { get; init; }

	public float WaterLevel { get; init; }

	/// <summary>How far inland of the shoreline the ground has finished climbing to <see cref="Land"/>.</summary>
	public float BeachWidth { get; init; }

	/// <summary>How far seaward of it the ground has finished dropping to the bed.</summary>
	public float SeaWidth { get; init; }

	/// <summary>How far under <see cref="WaterLevel"/> the sea bed lies.</summary>
	public float SeabedDepth { get; init; }

	/// <summary>
	/// The shape of the descent over the band between the two widths: 0 at the seaward end, 1 at the landward one.
	/// A straight line gives a constant slope; anything else is where the character of the beach comes from.
	/// </summary>
	public Curve Shore { get; init; }

	public float SeabedHeight => WaterLevel - SeabedDepth;

	/// <summary>The width of the whole transition. Floored so a profile with both widths at zero still has a direction.</summary>
	private float BandWidth => MathX.Clamp(SeaWidth + BeachWidth, 1.0f, float.MaxValue);



	/// <summary>
	/// The ground height at a place <paramref name="_DistanceInland"/> from the shore. The point itself only decides
	/// where the land plane is read, so a city that sits on a tilt carries that tilt out to the beach with it.
	/// </summary>
	public float SampleHeight(Vector3 _Point, float _DistanceInland)
	{
		var land = Land.SampleHeight(_Point);

		if (_DistanceInland >= BeachWidth)
			return land;

		if (_DistanceInland <= -SeaWidth)
			return SeabedHeight;

		var t = (_DistanceInland + SeaWidth) / BandWidth;

		return MathX.Lerp(SeabedHeight, land, Shore.Evaluate(t));
	}



	/// <summary>A straight run from the bed to the land. The neutral shape to start dragging from.</summary>
	public static Curve CreateDefaultShoreCurve() => new(new Curve.Frame(0.0f, 0.0f), new Curve.Frame(1.0f, 1.0f));
}
