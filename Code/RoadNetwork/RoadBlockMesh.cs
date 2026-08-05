using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Builds the ground inside a block. The outline sits at the top of the surrounding kerbs and follows whatever heights
/// those roads happen to be at; the middle is one flat plane. Between the two is a ramp, made by walking the outline
/// inwards and easing the height across — so the ground meets every road flush and levels out in the middle, without
/// anyone having to model the transition.
///
/// Where the outline and the plane already agree the ramp comes out flat and invisible, which means a block surrounded
/// by level roads needs no special case: it is the same construction with nothing to blend.
/// </summary>
public static class RoadBlockMesh
{
	/// <summary>Outline points that stray less than this off the line between their neighbours carry no shape.</summary>
	private const float SimplifyTolerance = 0.1f;

	/// <summary>
	/// How far the corner of an inset outline is allowed to run out from a sharp bend. Without a floor on the bisector
	/// the offset of a near-doubled-back corner goes to infinity and throws a spike across the whole block.
	/// </summary>
	private const float MinimumBisectorCosine = 0.25f;

	/// <summary>How many times the ramp is narrowed and retried before a block is given up on.</summary>
	private const int InsetAttempts = 4;

	private const float MinimumInsetArea = 1000.0f;

	/// <summary>Narrowest a ramp gets, however little room the block has. Below this it is a crease, not a slope.</summary>
	private const float MinimumRampWidth = 16.0f;

	/// <summary>
	/// How much of the way across a block one ramp may take. Under a half so the two ramps facing each other across a
	/// narrow block leave a strip of flat ground between them rather than meeting in a ridge.
	/// </summary>
	private const float MaximumRoomShare = 0.45f;

	/// <summary>How often the ramp widths are averaged along the outline before the loop is inset.</summary>
	private const int SmoothingPasses = 3;



	/// <summary>
	/// The block's ground, in <paramref name="_Origin"/>'s space. Null when the outline cannot be filled — a block far
	/// narrower than its ramp, or one whose outline is not a simple loop. Callers skip those rather than ship a mesh
	/// folded through itself.
	/// </summary>
	public static PolygonMesh Build(RoadBlock _Block, RoadBlockPlane _Plane, Transform _Origin, Material _Material, float _TextureRepeat, float _MinRampWidth, float _MaxSlope, int _RampSegments)
	{
		var boundary = Simplify(_Block.Boundary);

		if (boundary.Count < 3)
			return null;

		var widths = SolveRampWidths(boundary, _Plane, _MinRampWidth, _MaxSlope);

		if (!TryInsetWithRetry(boundary, _Plane, widths, out var inset))
			return null;

		var triangles = Triangulate(inset);

		if (triangles is null)
			return null;

		var mesh = new PolygonMesh();
		var repeat = MathF.Max(1.0f, _TextureRepeat);
		var segments = Math.Max(1, _RampSegments);

		var rings = BuildRings(boundary, inset, _Plane, segments);
		var handles = new HalfEdgeMesh.VertexHandle[rings.Count][];
		var uvs = new Vector2[rings.Count][];

		for (var ring = 0; ring < rings.Count; ring++)
		{
			handles[ring] = new HalfEdgeMesh.VertexHandle[boundary.Count];
			uvs[ring] = new Vector2[boundary.Count];

			for (var i = 0; i < boundary.Count; i++)
			{
				handles[ring][i] = mesh.AddVertices(_Origin.PointToLocal(rings[ring][i]))[0];
				uvs[ring][i] = new Vector2(rings[ring][i].x, rings[ring][i].y) / repeat;
			}
		}

		AddRamp(mesh, _Material, handles, uvs, boundary.Count);
		AddPlateau(mesh, _Material, handles[^1], uvs[^1], triangles);

		return mesh;
	}



	/// <summary>
	/// How far the ramp reaches in at every point of the outline. A single width for the whole block is what turns a big
	/// drop into a wall: the height difference to the middle is not the same all the way round — a block can meet one
	/// road level and the next one several hundred units below it — so the width has to come from the drop rather than
	/// the other way about. Each point gets whatever it needs to stay under <paramref name="_MaxSlope"/>, and is then
	/// held back to the room the block actually has there so two facing ramps meet in the middle instead of crossing.
	/// </summary>
	private static float[] SolveRampWidths(List<Vector3> _Boundary, RoadBlockPlane _Plane, float _MinWidth, float _MaxSlope)
	{
		var widths = new float[_Boundary.Count];
		var slope = MathF.Max(0.01f, _MaxSlope);

		for (var i = 0; i < _Boundary.Count; i++)
		{
			var drop = MathF.Abs(_Plane.SampleHeight(_Boundary[i]) - _Boundary[i].z);

			widths[i] = MathF.Max(_MinWidth, drop / slope);
		}

		LimitToAvailableRoom(_Boundary, widths);

		// Neighbouring points can want very different widths — one corner of a block meets a road that has climbed away
		// while the next is still level. Easing the width along the outline is what keeps the foot of the ramp a curve
		// instead of a staircase.
		for (var pass = 0; pass < SmoothingPasses; pass++)
			SmoothWidths(widths);

		LimitToAvailableRoom(_Boundary, widths);

		return widths;
	}



	private static void SmoothWidths(float[] _Widths)
	{
		var source = new float[_Widths.Length];

		Array.Copy(_Widths, source, _Widths.Length);

		for (var i = 0; i < _Widths.Length; i++)
		{
			var previous = source[(i - 1 + source.Length) % source.Length];
			var next = source[(i + 1) % source.Length];

			_Widths[i] = (previous + source[i] + next) / 3.0f;
		}
	}



	/// <summary>
	/// Caps every width at a share of the distance to the far side of the block, measured along the direction that point
	/// insets in. Without this a block narrower than its ramps wants to fold through itself, and the only way out was to
	/// narrow the ramp everywhere — which is exactly what puts a wall on the one corner that needed the width most.
	/// </summary>
	private static void LimitToAvailableRoom(List<Vector3> _Boundary, float[] _Widths)
	{
		for (var i = 0; i < _Boundary.Count; i++)
		{
			var bisector = GetInwardBisector(_Boundary, i, out var cosine);
			var reach = GetReach(_Boundary, i, bisector);

			// A corner slides along its bisector by width/cosine, not by width, so the room it has to fit into is the
			// ramp's width times that same cosine. Measuring the two in different units is what lets the tip of a wedge
			// overshoot the far side and take the whole block's ramp down with it on the retry.
			_Widths[i] = MathF.Max(MinimumRampWidth, MathF.Min(_Widths[i], reach * MaximumRoomShare * cosine));
		}
	}



	/// <summary>Distance from a point on the outline to the far side of the block, along <paramref name="_Direction"/>.</summary>
	private static float GetReach(List<Vector3> _Boundary, int _Index, Vector2 _Direction)
	{
		var origin = new Vector2(_Boundary[_Index].x, _Boundary[_Index].y);
		var nearest = float.MaxValue;

		for (var j = 0; j < _Boundary.Count; j++)
		{
			var next = (j + 1) % _Boundary.Count;

			// The two edges meeting at this point are the ones it is leaving, not something for it to run into.
			if (j == _Index || next == _Index)
				continue;

			if (TryIntersectRay(origin, _Direction, _Boundary[j], _Boundary[next], out var distance) && distance < nearest)
				nearest = distance;
		}

		return nearest;
	}



	private static bool TryIntersectRay(Vector2 _Origin, Vector2 _Direction, Vector3 _From, Vector3 _To, out float _Distance)
	{
		_Distance = 0.0f;

		var edge = new Vector2(_To.x - _From.x, _To.y - _From.y);
		var denominator = _Direction.x * edge.y - _Direction.y * edge.x;

		if (MathF.Abs(denominator) < 0.0001f)
			return false;

		var offset = new Vector2(_From.x - _Origin.x, _From.y - _Origin.y);

		var along = (offset.x * edge.y - offset.y * edge.x) / denominator;
		var across = (offset.x * _Direction.y - offset.y * _Direction.x) / denominator;

		if (along <= 0.0001f || across < 0.0f || across > 1.0f)
			return false;

		_Distance = along;

		return true;
	}



	/// <summary>
	/// The direction a point on the outline insets in, and how much the corner it sits on stretches that offset.
	/// The outline is counter-clockwise, so the block is to the left of every edge and the left normal points in.
	/// </summary>
	private static Vector2 GetInwardBisector(List<Vector3> _Boundary, int _Index, out float _Cosine)
	{
		var previous = _Boundary[(_Index - 1 + _Boundary.Count) % _Boundary.Count];
		var current = _Boundary[_Index];
		var next = _Boundary[(_Index + 1) % _Boundary.Count];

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
	/// The rings the surface is stepped through, outermost first. Ring 0 is the outline at its own heights and the last
	/// is the inset loop, flat on the plane; the ones between ease across on a smoothstep so the ramp has no crease at
	/// either end.
	/// </summary>
	private static List<Vector3[]> BuildRings(List<Vector3> _Boundary, List<Vector3> _Inset, RoadBlockPlane _Plane, int _Segments)
	{
		var rings = new List<Vector3[]>(_Segments + 1) { _Boundary.ToArray() };

		for (var ring = 1; ring <= _Segments; ring++)
		{
			var t = (float)ring / _Segments;
			var eased = t * t * (3.0f - 2.0f * t);

			var points = new Vector3[_Boundary.Count];

			for (var i = 0; i < _Boundary.Count; i++)
			{
				var point = Vector3.Lerp(_Boundary[i], _Inset[i], t);

				points[i] = point.WithZ(MathX.Lerp(_Boundary[i].z, _Plane.SampleHeight(point), eased));
			}

			rings.Add(points);
		}

		return rings;
	}



	private static void AddRamp(PolygonMesh _Mesh, Material _Material, HalfEdgeMesh.VertexHandle[][] _Handles, Vector2[][] _Uvs, int _Count)
	{
		for (var ring = 0; ring < _Handles.Length - 1; ring++)
		{
			for (var i = 0; i < _Count; i++)
			{
				var next = (i + 1) % _Count;

				// The outline runs counter-clockwise, so stepping along it and then inwards winds the quad face up.
				MeshUtility.AddTexturedQuad(_Mesh, _Material,
					_Handles[ring][i], _Handles[ring][next], _Handles[ring + 1][next], _Handles[ring + 1][i],
					_Uvs[ring][i], _Uvs[ring][next], _Uvs[ring + 1][next], _Uvs[ring + 1][i]);
			}
		}
	}



	private static void AddPlateau(PolygonMesh _Mesh, Material _Material, HalfEdgeMesh.VertexHandle[] _Handles, Vector2[] _Uvs, List<int> _Triangles)
	{
		for (var i = 0; i < _Triangles.Count; i += 3)
		{
			var a = _Triangles[i];
			var b = _Triangles[i + 1];
			var c = _Triangles[i + 2];

			MeshUtility.AddTexturedTriangle(_Mesh, _Material, _Handles[a], _Handles[b], _Handles[c], _Uvs[a], _Uvs[b], _Uvs[c]);
		}
	}



	/// <summary>
	/// Drops outline points that lie on the line between their neighbours. A straight side of a block arrives here as one
	/// point every few dozen units because that is how finely the road was sampled, and every one of them costs the ramp
	/// a column of quads and the self-intersection check another pass.
	/// </summary>
	private static List<Vector3> Simplify(List<Vector3> _Boundary)
	{
		if (_Boundary.Count < 4)
			return new List<Vector3>(_Boundary);

		var simplified = new List<Vector3>(_Boundary.Count);

		var anchor = _Boundary[^1];

		for (var i = 0; i < _Boundary.Count; i++)
		{
			var current = _Boundary[i];
			var next = _Boundary[(i + 1) % _Boundary.Count];

			if (GetDistanceToLine(current, anchor, next) < SimplifyTolerance)
				continue;

			simplified.Add(current);
			anchor = current;
		}

		// A perfectly circular outline can lose every point to the tolerance; the original is always a usable fallback.
		return simplified.Count >= 3 ? simplified : new List<Vector3>(_Boundary);
	}



	private static float GetDistanceToLine(Vector3 _Point, Vector3 _From, Vector3 _To)
	{
		var line = _To - _From;
		var lengthSquared = line.LengthSquared;

		if (lengthSquared < 0.0001f)
			return Vector3.DistanceBetween(_Point, _From);

		var t = (Vector3.Dot(_Point - _From, line) / lengthSquared).Clamp(0.0f, 1.0f);

		return Vector3.DistanceBetween(_Point, _From + line * t);
	}



	/// <summary>
	/// Insets the outline, narrowing the ramp until the result is a loop that still holds together. A block can be
	/// thinner than the ramp is wide — a strip between two roads that nearly touch — and there the full-width inset folds
	/// through itself. Halving is what lets those come out as a shallower ramp instead of nothing at all.
	/// </summary>
	private static bool TryInsetWithRetry(List<Vector3> _Boundary, RoadBlockPlane _Plane, float[] _Widths, out List<Vector3> _Inset)
	{
		var scale = 1.0f;

		for (var attempt = 0; attempt < InsetAttempts; attempt++)
		{
			if (TryInset(_Boundary, _Plane, _Widths, scale, out _Inset))
				return true;

			scale *= 0.5f;
		}

		_Inset = null;

		return false;
	}



	private static bool TryInset(List<Vector3> _Boundary, RoadBlockPlane _Plane, float[] _Widths, float _Scale, out List<Vector3> _Inset)
	{
		_Inset = new List<Vector3>(_Boundary.Count);

		for (var i = 0; i < _Boundary.Count; i++)
		{
			var current = _Boundary[i];
			var bisector = GetInwardBisector(_Boundary, i, out var cosine);
			var offset = bisector * (_Widths[i] * _Scale / cosine);

			var point = new Vector3(current.x + offset.x, current.y + offset.y, 0.0f);

			_Inset.Add(point.WithZ(_Plane.SampleHeight(point)));
		}

		return IsUsableLoop(_Boundary, _Inset);
	}



	private static Vector2 GetDirection(Vector3 _From, Vector3 _To)
	{
		var direction = new Vector2(_To.x - _From.x, _To.y - _From.y);

		return direction.Length < 0.0001f ? new Vector2(1.0f, 0.0f) : direction.Normal;
	}



	/// <summary>
	/// Whether an inset outline is still the same loop, only smaller. Two things give it away when it is not: an edge
	/// that came out pointing back the way it came, which is a corner that overshot its opposite side, and two edges
	/// crossing, which is the loop folded through itself.
	/// </summary>
	private static bool IsUsableLoop(List<Vector3> _Boundary, List<Vector3> _Inset)
	{
		for (var i = 0; i < _Inset.Count; i++)
		{
			var next = (i + 1) % _Inset.Count;

			var original = new Vector2(_Boundary[next].x - _Boundary[i].x, _Boundary[next].y - _Boundary[i].y);
			var offset = new Vector2(_Inset[next].x - _Inset[i].x, _Inset[next].y - _Inset[i].y);

			if (original.Length < 0.0001f)
				continue;

			if (offset.Length < 0.0001f || Vector2.Dot(original.Normal, offset.Normal) <= 0.0f)
				return false;
		}

		for (var i = 0; i < _Inset.Count; i++)
		{
			for (var j = i + 2; j < _Inset.Count; j++)
			{
				// The first and last edges share a point, so they are neighbours like any other adjacent pair.
				if (i == 0 && j == _Inset.Count - 1)
					continue;

				if (SegmentsCross(_Inset[i], _Inset[(i + 1) % _Inset.Count], _Inset[j], _Inset[(j + 1) % _Inset.Count]))
					return false;
			}
		}

		return GetSignedArea(_Inset) >= MinimumInsetArea;
	}



	private static bool SegmentsCross(Vector3 _A0, Vector3 _A1, Vector3 _B0, Vector3 _B1)
	{
		var d0 = Cross(_A1 - _A0, _B0 - _A0);
		var d1 = Cross(_A1 - _A0, _B1 - _A0);
		var d2 = Cross(_B1 - _B0, _A0 - _B0);
		var d3 = Cross(_B1 - _B0, _A1 - _B0);

		return d0 > 0.0f != d1 > 0.0f && d2 > 0.0f != d3 > 0.0f;
	}



	private static float Cross(Vector3 _A, Vector3 _B) => _A.x * _B.y - _A.y * _B.x;



	private static float GetSignedArea(List<Vector3> _Polygon)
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



	/// <summary>
	/// Ear clipping over the flat middle. Blocks are not all convex — a road cutting a corner off leaves an L — and this
	/// handles any loop that does not cross itself, which the inset has already checked for.
	/// Null when no ear can be found, which means the loop was not simple after all.
	/// </summary>
	private static List<int> Triangulate(List<Vector3> _Polygon)
	{
		var triangles = new List<int>((_Polygon.Count - 2) * 3);
		var remaining = new List<int>(_Polygon.Count);

		for (var i = 0; i < _Polygon.Count; i++)
			remaining.Add(i);

		while (remaining.Count > 2)
		{
			var clipped = false;

			for (var i = 0; i < remaining.Count; i++)
			{
				var i0 = remaining[(i - 1 + remaining.Count) % remaining.Count];
				var i1 = remaining[i];
				var i2 = remaining[(i + 1) % remaining.Count];

				var a = _Polygon[i0];
				var b = _Polygon[i1];
				var c = _Polygon[i2];

				// Counter-clockwise, so a corner that turns left is convex and a candidate for an ear.
				if (Cross(b - a, c - b) <= 0.0f)
					continue;

				if (!IsEar(_Polygon, remaining, i0, i1, i2))
					continue;

				triangles.Add(i0);
				triangles.Add(i1);
				triangles.Add(i2);

				remaining.RemoveAt(i);
				clipped = true;

				break;
			}

			if (!clipped)
				return null;
		}

		return triangles;
	}



	private static bool IsEar(List<Vector3> _Polygon, List<int> _Remaining, int _I0, int _I1, int _I2)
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
}
