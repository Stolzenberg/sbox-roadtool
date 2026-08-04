using System;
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
	/// <summary>How far a corner of an offset loop may run out from a sharp bend before its bisector is held back.</summary>
	private const float MinimumBisectorCosine = 0.25f;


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



	/// <summary>
	/// Whether the two segments properly cross — each one strictly straddling the other's line. Touching at a shared
	/// endpoint or lying along each other gives a determinant of zero and does not count, which is what a bridged
	/// outline needs: it meets itself at every bridge by construction, and a test that called that a crossing would
	/// reject every shape with a hole in it.
	/// </summary>
	public static bool SegmentsCross(Vector3 _A0, Vector3 _A1, Vector3 _B0, Vector3 _B1)
	{
		var d0 = Cross(_A1 - _A0, _B0 - _A0);
		var d1 = Cross(_A1 - _A0, _B1 - _A0);
		var d2 = Cross(_B1 - _B0, _A0 - _B0);
		var d3 = Cross(_B1 - _B0, _A1 - _B0);

		return d0 * d1 < 0.0f && d2 * d3 < 0.0f;
	}



	/// <summary>
	/// Whether an offset loop is still the same loop, only moved. This is the test that catches an inward offset which
	/// has eaten straight through the shape: it comes back out the far side as a perfectly simple, correctly wound loop
	/// of its own, and the only thing that gives it away is every edge pointing back the way it came.
	/// </summary>
	public static bool KeepsDirection(IReadOnlyList<Vector3> _Original, IReadOnlyList<Vector3> _Moved)
	{
		if (_Original.Count != _Moved.Count)
			return false;

		for (var i = 0; i < _Original.Count; i++)
		{
			var next = (i + 1) % _Original.Count;

			var original = new Vector2(_Original[next].x - _Original[i].x, _Original[next].y - _Original[i].y);
			var moved = new Vector2(_Moved[next].x - _Moved[i].x, _Moved[next].y - _Moved[i].y);

			if (original.Length < 0.0001f)
				continue;

			if (moved.Length < 0.0001f || Vector2.Dot(original.Normal, moved.Normal) <= 0.0f)
				return false;
		}

		return true;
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



	/// <summary>
	/// The loop moved <paramref name="_Distance"/> towards its own inside — outwards for a negative distance. Every
	/// corner slides along its bisector, which keeps one offset point per source point and so keeps two offsets of the
	/// same loop lofted against each other without any correspondence to work out.
	/// Heights are carried across untouched; what a ring sits at is the caller's business.
	/// </summary>
	public static List<Vector3> Offset(IReadOnlyList<Vector3> _Polygon, float _Distance)
	{
		var offset = new List<Vector3>(_Polygon.Count);

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var bisector = GetInwardBisector(_Polygon, i, out var cosine);
			var slide = bisector * (_Distance / cosine);

			offset.Add(new Vector3(_Polygon[i].x + slide.x, _Polygon[i].y + slide.y, _Polygon[i].z));
		}

		return offset;
	}



	/// <summary>
	/// The direction a point on a counter-clockwise loop moves in to go inwards, and how far a corner overshoots a plain
	/// offset. Floored, because the bisector of a corner that nearly doubles back goes to infinity and would throw a
	/// spike across the whole shape.
	/// </summary>
	public static Vector2 GetInwardBisector(IReadOnlyList<Vector3> _Polygon, int _Index, out float _Cosine)
	{
		var previous = _Polygon[(_Index - 1 + _Polygon.Count) % _Polygon.Count];
		var current = _Polygon[_Index];
		var next = _Polygon[(_Index + 1) % _Polygon.Count];

		var incoming = GetDirection(previous, current);
		var outgoing = GetDirection(current, next);

		var inwardIncoming = new Vector2(-incoming.y, incoming.x);
		var inwardOutgoing = new Vector2(-outgoing.y, outgoing.x);

		var bisector = inwardIncoming + inwardOutgoing;
		bisector = bisector.Length < 0.0001f ? inwardIncoming : bisector.Normal;

		_Cosine = MathF.Max(Vector2.Dot(bisector, inwardIncoming), MinimumBisectorCosine);

		return bisector;
	}



	/// <summary>
	/// How many pieces each edge of the loop has to be cut into for none to be longer than
	/// <paramref name="_MaxEdgeLength"/>.
	/// Deliberately separate from <see cref="Subdivide"/>, because subdividing before offsetting is wrong and the split
	/// is what makes that hard to do by accident: the extra points along an edge all offset straight inwards while the
	/// corner between two edges offsets along its bisector, so the two offset edges overrun each other and the loop
	/// crosses itself at every convex corner. Offset first, then subdivide every ring by the counts taken from the
	/// original — that keeps a point for every point, which is what the rings are lofted on.
	/// </summary>
	public static List<int> GetSubdivisionCounts(IReadOnlyList<Vector3> _Polygon, float _MaxEdgeLength)
	{
		var counts = new List<int>(_Polygon.Count);
		var maximum = MathF.Max(1.0f, _MaxEdgeLength);

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var length = Vector3.DistanceBetween(_Polygon[i], _Polygon[(i + 1) % _Polygon.Count]);

			counts.Add(Math.Max(1, (int)MathF.Ceiling(length / maximum)));
		}

		return counts;
	}



	/// <summary>The loop with each edge cut into the matching number of pieces from <see cref="GetSubdivisionCounts"/>.</summary>
	public static List<Vector3> Subdivide(IReadOnlyList<Vector3> _Polygon, IReadOnlyList<int> _Counts)
	{
		var subdivided = new List<Vector3>(_Polygon.Count);

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var from = _Polygon[i];
			var to = _Polygon[(i + 1) % _Polygon.Count];

			subdivided.Add(from);

			var steps = i < _Counts.Count ? _Counts[i] : 1;

			for (var step = 1; step < steps; step++)
				subdivided.Add(Vector3.Lerp(from, to, (float)step / steps));
		}

		return subdivided;
	}



	/// <summary>
	/// Drops points that lie within <paramref name="_Tolerance"/> of the line between the ones either side of them. A
	/// road network's hull arrives with a point every few dozen units because that is how finely the roads were sampled,
	/// and ear clipping is cubic in that count — a straight kerb costing two hundred points is what turns meshing the
	/// ground behind it into an afternoon.
	/// </summary>
	public static List<Vector3> Simplify(IReadOnlyList<Vector3> _Polygon, float _Tolerance, int _MaxPoints)
	{
		var maximum = Math.Max(3, _MaxPoints);

		if (_Polygon.Count < 4)
			return new List<Vector3>(_Polygon);

		var simplified = new List<Vector3>(_Polygon.Count);
		var anchor = _Polygon[^1];

		for (var i = 0; i < _Polygon.Count; i++)
		{
			var current = _Polygon[i];
			var next = _Polygon[(i + 1) % _Polygon.Count];

			if (GetDistanceToLine(current, anchor, next) < _Tolerance)
				continue;

			simplified.Add(current);
			anchor = current;
		}

		// A smoothly curved loop loses every one of its points: nowhere on it does a corner stand far enough off the line
		// between its neighbours. Handing the original back would give the caller the full-resolution outline, which is
		// the one thing this exists to avoid, so take an even sample of it instead.
		if (simplified.Count < 3)
			return Subsample(_Polygon, Math.Min(maximum, _Polygon.Count));

		// The tolerance says how much shape may be lost; this says how much the caller can afford. Ear clipping is cubic
		// in the point count, so a hull that stays dense despite the tolerance has to be cut down regardless.
		return simplified.Count > maximum ? Subsample(simplified, maximum) : simplified;
	}



	private static List<Vector3> Subsample(IReadOnlyList<Vector3> _Polygon, int _Count)
	{
		var target = Math.Clamp(_Count, 3, _Polygon.Count);
		var sampled = new List<Vector3>(target);

		for (var i = 0; i < target; i++)
			sampled.Add(_Polygon[(int)((long)i * _Polygon.Count / target)]);

		return sampled;
	}



	public static float GetDistanceToLine(Vector3 _Point, Vector3 _From, Vector3 _To)
	{
		var line = _To - _From;
		var lengthSquared = line.LengthSquared;

		if (lengthSquared < 0.0001f)
			return Vector3.DistanceBetween(_Point, _From);

		var t = (Vector3.Dot(_Point - _From, line) / lengthSquared).Clamp(0.0f, 1.0f);

		return Vector3.DistanceBetween(_Point, _From + line * t);
	}



	/// <summary>
	/// Ear clipping over a simple loop, returning index triples into it. Handles any shape that does not cross itself,
	/// concave ones included. Null when no ear can be found, which means it was not simple after all.
	///
	/// A point sitting flat between its neighbours is an ear too, and has to be clipped even though it makes no
	/// triangle: an edge cut into pieces is nothing but flat points, and refusing them leaves the walk with a straight
	/// line it cannot reduce. Strictly convex corners are taken first so the flat ones only come into it once there is
	/// nothing better, which keeps the triangles the same shape they were before flat points were allowed at all.
	/// </summary>
	public static List<int> Triangulate(IReadOnlyList<Vector3> _Polygon)
	{
		var triangles = new List<int>((_Polygon.Count - 2) * 3);
		var remaining = new List<int>(_Polygon.Count);

		for (var i = 0; i < _Polygon.Count; i++)
			remaining.Add(i);

		while (remaining.Count > 2)
		{
			if (!TryClipEar(_Polygon, remaining, triangles, true) && !TryClipEar(_Polygon, remaining, triangles, false))
				return null;
		}

		return triangles;
	}



	private static bool TryClipEar(IReadOnlyList<Vector3> _Polygon, List<int> _Remaining, List<int> _Triangles, bool _StrictlyConvex)
	{
		for (var i = 0; i < _Remaining.Count; i++)
		{
			var i0 = _Remaining[(i - 1 + _Remaining.Count) % _Remaining.Count];
			var i1 = _Remaining[i];
			var i2 = _Remaining[(i + 1) % _Remaining.Count];

			var a = _Polygon[i0];
			var b = _Polygon[i1];
			var c = _Polygon[i2];

			// Counter-clockwise, so a corner that turns right is reflex and never an ear.
			var turn = Cross(b - a, c - b);

			if (turn < 0.0f || (_StrictlyConvex && turn <= 0.0f))
				continue;

			if (!IsEar(_Polygon, _Remaining, i0, i1, i2))
				continue;

			// A flat corner has no area to contribute; it only needs taking out of the way.
			if (turn > 0.0f)
			{
				_Triangles.Add(i0);
				_Triangles.Add(i1);
				_Triangles.Add(i2);
			}

			_Remaining.RemoveAt(i);

			return true;
		}

		return false;
	}



	/// <summary>
	/// Cuts each hole into the outer loop so what is left is one simple loop that ear clipping can chew through. Every
	/// hole is joined to the outer boundary by a pair of coincident edges — a slit of no width, which adds no surface
	/// and leaves the outline traceable in one pass.
	/// Null when a bridge could not be placed without crossing something, which is the caller's cue to give up rather
	/// than mesh a shape folded through itself.
	/// </summary>
	public static List<Vector3> BridgeHoles(IReadOnlyList<Vector3> _Outer, IReadOnlyList<IReadOnlyList<Vector3>> _Holes)
	{
		var merged = new List<Vector3>(_Outer);

		// Rightmost hole first: its bridge runs out to the right and would otherwise have to cross the ones still to be
		// cut in, which is the one ordering that keeps the simple ray test enough.
		var ordered = new List<IReadOnlyList<Vector3>>(_Holes);

		ordered.Sort((a, b) => GetRightmost(b).x.CompareTo(GetRightmost(a).x));

		foreach (var hole in ordered)
		{
			if (hole.Count < 3)
				continue;

			merged = BridgeHole(merged, hole);

			if (merged is null)
				return null;
		}

		return IsSimple(merged) ? merged : null;
	}



	private static List<Vector3> BridgeHole(List<Vector3> _Outer, IReadOnlyList<Vector3> _Hole)
	{
		var entry = GetRightmostIndex(_Hole);
		var origin = _Hole[entry];

		var bridge = -1;
		var nearest = float.MaxValue;

		// The bridge leaves the hole at its rightmost point and runs out along +X to whatever it hits first. Taking the
		// far end of that edge - the corner the ray passed on its way out - is what keeps the join inside the ring.
		for (var i = 0; i < _Outer.Count; i++)
		{
			var next = (i + 1) % _Outer.Count;

			if (!TryIntersectRayX(origin, _Outer[i], _Outer[next], out var distance) || distance >= nearest)
				continue;

			nearest = distance;
			bridge = _Outer[i].x > _Outer[next].x ? i : next;
		}

		if (bridge < 0)
			return null;

		var merged = new List<Vector3>(_Outer.Count + _Hole.Count + 2);

		for (var i = 0; i <= bridge; i++)
			merged.Add(_Outer[i]);

		// The hole is wound the opposite way to the outer loop, so walking it in its own order from the entry point and
		// back keeps the whole thing one consistent counter-clockwise outline.
		for (var i = 0; i <= _Hole.Count; i++)
			merged.Add(_Hole[(entry + i) % _Hole.Count]);

		for (var i = bridge; i < _Outer.Count; i++)
			merged.Add(_Outer[i]);

		return merged;
	}



	/// <summary>Where a ray cast along +X from the point meets the segment, if it does at all.</summary>
	private static bool TryIntersectRayX(Vector3 _Origin, Vector3 _From, Vector3 _To, out float _Distance)
	{
		_Distance = 0.0f;

		if (_From.y > _Origin.y == _To.y > _Origin.y)
			return false;

		var crossingX = _From.x + (_Origin.y - _From.y) / (_To.y - _From.y) * (_To.x - _From.x);

		if (crossingX < _Origin.x)
			return false;

		_Distance = crossingX - _Origin.x;

		return true;
	}



	private static Vector3 GetRightmost(IReadOnlyList<Vector3> _Polygon) => _Polygon[GetRightmostIndex(_Polygon)];



	private static int GetRightmostIndex(IReadOnlyList<Vector3> _Polygon)
	{
		var best = 0;

		for (var i = 1; i < _Polygon.Count; i++)
		{
			if (_Polygon[i].x > _Polygon[best].x)
				best = i;
		}

		return best;
	}



	private static bool IsEar(IReadOnlyList<Vector3> _Polygon, List<int> _Remaining, int _I0, int _I1, int _I2)
	{
		var a = _Polygon[_I0];
		var b = _Polygon[_I1];
		var c = _Polygon[_I2];

		foreach (var index in _Remaining)
		{
			if (index == _I0 || index == _I1 || index == _I2)
				continue;

			if (IsInsideTriangle(_Polygon[index], a, b, c))
				return false;
		}

		return true;
	}



	private static bool IsInsideTriangle(Vector3 _Point, Vector3 _A, Vector3 _B, Vector3 _C)
	{
		return Cross(_B - _A, _Point - _A) > 0.0f
			&& Cross(_C - _B, _Point - _B) > 0.0f
			&& Cross(_A - _C, _Point - _C) > 0.0f;
	}



	private static Vector2 GetDirection(Vector3 _From, Vector3 _To)
	{
		var direction = new Vector2(_To.x - _From.x, _To.y - _From.y);

		return direction.Length < 0.0001f ? new Vector2(1.0f, 0.0f) : direction.Normal;
	}



	private static float Cross(Vector3 _A, Vector3 _B) => _A.x * _B.y - _A.y * _B.x;
}
