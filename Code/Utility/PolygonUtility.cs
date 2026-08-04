using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Plan-view polygon tests, shared by everything that has to reason about an outline rather than mesh one. Z is ignored
/// throughout: every question asked here — which way round a loop goes, whether it crosses itself, what is inside it —
/// is a question about the ground plan, and the heights come from elsewhere.
/// </summary>
public static class PolygonUtility
{
	/// <summary>Twice the signed area, by the shoelace formula. Positive when the loop runs counter-clockwise.</summary>
	public static float GetSignedArea(IReadOnlyList<Vector3> _Polygon)
	{
		var doubled = 0.0f;

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var a = _Polygon[i];
			var b = _Polygon[(i + 1) % _Polygon.Count];

			doubled += a.x * b.y - b.x * a.y;
		}

		return doubled * 0.5f;
	}



	public static bool IsCounterClockwise(IReadOnlyList<Vector3> _Polygon) => GetSignedArea(_Polygon) > 0.0f;



	/// <summary>
	/// Whether the loop is simple: no two of its edges cross. Neighbouring edges share a point by construction and are
	/// skipped, so only the pairs that have no business touching are tested.
	/// </summary>
	public static bool IsSimple(IReadOnlyList<Vector3> _Polygon)
	{
		if (_Polygon.Count < 3)
			return false;

		for (var i = 0; i < _Polygon.Count; i++)
		{
			for (var j = i + 2; j < _Polygon.Count; j++)
			{
				// The first and last edges share a point, so they are neighbours like any other adjacent pair.
				if (i == 0 && j == _Polygon.Count - 1)
					continue;

				var a0 = _Polygon[i];
				var a1 = _Polygon[(i + 1) % _Polygon.Count];
				var b0 = _Polygon[j];
				var b1 = _Polygon[(j + 1) % _Polygon.Count];

				if (SegmentsCross(a0, a1, b0, b1))
					return false;
			}
		}

		return true;
	}



	public static bool SegmentsCross(Vector3 _A0, Vector3 _A1, Vector3 _B0, Vector3 _B1)
	{
		var d0 = Cross(_A1 - _A0, _B0 - _A0);
		var d1 = Cross(_A1 - _A0, _B1 - _A0);
		var d2 = Cross(_B1 - _B0, _A0 - _B0);
		var d3 = Cross(_B1 - _B0, _A1 - _B0);

		return d0 > 0.0f != d1 > 0.0f && d2 > 0.0f != d3 > 0.0f;
	}



	/// <summary>
	/// Whether the point is inside the loop, by counting the edges a ray cast along +X crosses. An odd count is inside.
	/// Winding does not matter, which is what lets the same test serve an outline and the holes in it.
	/// </summary>
	public static bool ContainsPoint(IReadOnlyList<Vector3> _Polygon, Vector3 _Point)
	{
		var inside = false;

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var a = _Polygon[i];
			var b = _Polygon[(i + 1) % _Polygon.Count];

			// Half-open in y so a point level with a shared vertex is counted by one of the two edges, never both.
			if (a.y > _Point.y == b.y > _Point.y)
				continue;

			var crossingX = a.x + (_Point.y - a.y) / (b.y - a.y) * (b.x - a.x);

			if (crossingX > _Point.x)
				inside = !inside;
		}

		return inside;
	}



	/// <summary>
	/// Distance from the point to the nearest edge of the loop, positive inside it and negative out. This is the one
	/// reading the coast profile is a function of: how far inland a place is, with the shoreline at zero.
	/// </summary>
	public static float GetSignedDistance(IReadOnlyList<Vector3> _Polygon, Vector3 _Point)
	{
		var nearest = float.MaxValue;

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var distance = GetDistanceToSegment(_Point, _Polygon[i], _Polygon[(i + 1) % _Polygon.Count]);

			if (distance < nearest)
				nearest = distance;
		}

		return ContainsPoint(_Polygon, _Point) ? nearest : -nearest;
	}



	/// <summary>Distance in plan view from a point to a segment, ignoring the height of all three.</summary>
	public static float GetDistanceToSegment(Vector3 _Point, Vector3 _From, Vector3 _To)
	{
		var edge = new Vector2(_To.x - _From.x, _To.y - _From.y);
		var offset = new Vector2(_Point.x - _From.x, _Point.y - _From.y);

		var lengthSquared = edge.LengthSquared;
		var t = lengthSquared <= 0.0001f ? 0.0f : (Vector2.Dot(offset, edge) / lengthSquared).Clamp(0.0f, 1.0f);

		return (offset - edge * t).Length;
	}



	private static float Cross(Vector3 _A, Vector3 _B) => _A.x * _B.y - _A.y * _B.x;
}
