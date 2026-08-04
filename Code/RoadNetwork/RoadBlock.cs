using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>How a block picks the height of its flat middle.</summary>
public enum RoadBlockHeightMode
{
	/// <summary>Take the network's setting. Only meaningful as a per-block override.</summary>
	Inherit,

	/// <summary>
	/// Least-squares plane through the outline. A block whose surrounding roads are level comes out exactly as
	/// <see cref="Average"/> does, and one in a hill comes out tilted with it instead of horizontal with a cliff on the
	/// high side — which is why this is the default.
	/// </summary>
	PlaneFit,

	/// <summary>A horizontal plane at the outline's mean height, weighted by edge length.</summary>
	Average,

	/// <summary>A horizontal plane at a height the block carries itself.</summary>
	Manual
}

/// <summary>
/// The plane a block's middle is flat on, as <c>z = Gradient·xy + Offset</c>. Horizontal whenever the gradient is zero,
/// which is what every level block ends up with.
/// </summary>
public readonly struct RoadBlockPlane
{
	public Vector2 Gradient { get; init; }
	public float Offset { get; init; }

	public float SampleHeight(Vector3 _Point) => Gradient.x * _Point.x + Gradient.y * _Point.y + Offset;

	public static RoadBlockPlane Horizontal(float _Height) => new() { Gradient = Vector2.Zero, Offset = _Height };



	/// <summary>
	/// Mean height of an outline weighted by edge length, so a long straight side counts for more than the handful of
	/// points a junction fillet packs into its corner.
	/// </summary>
	public static float GetWeightedAverageHeight(IReadOnlyList<Vector3> _Outline)
	{
		var weighted = 0.0f;
		var total = 0.0f;

		for (var i = 0; i < _Outline.Count; i++)
		{
			var weight = GetVertexWeight(_Outline, i);

			weighted += _Outline[i].z * weight;
			total += weight;
		}

		return total > 0.0001f ? weighted / total : 0.0f;
	}



	/// <summary>Least squares fit of z over x and y, solved through the 3x3 normal equations by Cramer's rule.</summary>
	public static bool TryFit(IReadOnlyList<Vector3> _Outline, out RoadBlockPlane _Plane)
	{
		_Plane = default;

		if (_Outline.Count < 3)
			return false;

		var origin = GetCentroid(_Outline);

		double sxx = 0.0, sxy = 0.0, syy = 0.0, sx = 0.0, sy = 0.0, s1 = 0.0, sxz = 0.0, syz = 0.0, sz = 0.0;

		for (var i = 0; i < _Outline.Count; i++)
		{
			var weight = GetVertexWeight(_Outline, i);

			// Fitted around the centroid: the raw coordinates are world positions in the thousands, and squaring those
			// into the normal equations is what makes the determinant collapse into rounding noise.
			double x = _Outline[i].x - origin.x;
			double y = _Outline[i].y - origin.y;
			double z = _Outline[i].z;

			sxx += weight * x * x;
			sxy += weight * x * y;
			syy += weight * y * y;
			sx += weight * x;
			sy += weight * y;
			s1 += weight;
			sxz += weight * x * z;
			syz += weight * y * z;
			sz += weight * z;
		}

		var determinant = sxx * (syy * s1 - sy * sy) - sxy * (sxy * s1 - sy * sx) + sx * (sxy * sy - syy * sx);

		// An outline that is a straight line in plan view has no plane to fit. It has no area either, so this only ever
		// fires on something already on its way to being rejected.
		if (Math.Abs(determinant) < 1e-6)
			return false;

		var a = (sxz * (syy * s1 - sy * sy) - sxy * (syz * s1 - sy * sz) + sx * (syz * sy - syy * sz)) / determinant;
		var b = (sxx * (syz * s1 - sy * sz) - sxz * (sxy * s1 - sy * sx) + sx * (sxy * sz - syz * sx)) / determinant;
		var c = (sxx * (syy * sz - syz * sy) - sxy * (sxy * sz - syz * sx) + sxz * (sxy * sy - syy * sx)) / determinant;

		var gradient = new Vector2((float)a, (float)b);

		_Plane = new RoadBlockPlane
		{
			Gradient = gradient,
			Offset = (float)c - gradient.x * origin.x - gradient.y * origin.y
		};

		return true;
	}



	/// <summary>Half the length of the two outline edges a point sits between — its share of the perimeter.</summary>
	private static float GetVertexWeight(IReadOnlyList<Vector3> _Outline, int _Index)
	{
		var previous = _Outline[(_Index - 1 + _Outline.Count) % _Outline.Count];
		var current = _Outline[_Index];
		var next = _Outline[(_Index + 1) % _Outline.Count];

		return (Vector3.DistanceBetween(previous, current) + Vector3.DistanceBetween(current, next)) * 0.5f;
	}



	private static Vector3 GetCentroid(IReadOnlyList<Vector3> _Outline)
	{
		var sum = Vector3.Zero;

		foreach (var point in _Outline)
			sum += point;

		return sum / _Outline.Count;
	}
}

/// <summary>
/// A solved city block: the piece of ground enclosed by roads, which is to say one face of the network's planar graph.
/// <see cref="Boundary"/> runs counter-clockwise along the outer edge of the surrounding kerbs, at the top of them, and
/// is stitched from the very geometry the road and junction meshes are built on — so the ground starts exactly where the
/// pavement stops, with nothing in between to leave a void or an overlap.
/// Purely derived: the solver throws these away and rebuilds them whenever a road moves.
/// </summary>
public sealed class RoadBlock
{
	public List<Vector3> Boundary { get; init; } = [];

	/// <summary>The roads that enclose this block, in no particular order.</summary>
	public List<RoadComponent> Roads { get; init; } = [];

	public Vector3 Center { get; set; }

	/// <summary>Area in plan view. Positive by construction — a face that came out clockwise is the outside world.</summary>
	public float Area { get; set; }

	/// <summary>
	/// Identifies this block across re-solves so its overrides survive dragging a road around. Built from the enclosing
	/// roads' GameObject ids, same as a junction's, with an ordinal to separate the blocks that share a set of roads.
	/// </summary>
	public string Key { get; set; }



	/// <summary>The height plane for this block under <paramref name="_Mode"/>, fitted to the outline.</summary>
	public RoadBlockPlane SolvePlane(RoadBlockHeightMode _Mode, float _ManualHeight, float _MaxSlope)
	{
		if (_Mode == RoadBlockHeightMode.Manual)
			return RoadBlockPlane.Horizontal(_ManualHeight);

		var average = RoadBlockPlane.GetWeightedAverageHeight(Boundary);

		if (_Mode != RoadBlockHeightMode.PlaneFit || !RoadBlockPlane.TryFit(Boundary, out var fitted))
			return RoadBlockPlane.Horizontal(average);

		// A fit that comes out steeper than the ramps are allowed to be is not describing the ground any more — it is a
		// block with one road climbing hard along it, and tilting the whole middle to match would bury the other side.
		return fitted.Gradient.Length > _MaxSlope ? RoadBlockPlane.Horizontal(average) : fitted;
	}
}
