using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Builds the ground inside a block. The outline sits at the top of the surrounding kerbs and follows whatever heights
/// those roads happen to be at; the middle is one flat plane. Between the two the ground eases across, so it meets every
/// road flush and levels out in the middle without anyone having to model the transition.
///
/// The surface is the outline filled in and then divided down until it is fine enough to carry a curve, with every point
/// of it set by how far it stands from the roads around it: at the kerb it is the kerb's own height, a ramp width in it
/// is the plane, and in between it eases from one to the other. Nothing is offset or walked inwards, which is what lets
/// the ramp be any width at all — ask for one wider than the block is across and the middle simply never quite reaches
/// the plane, and the block comes out as a dish rather than as a hole where the ground could not be worked out.
///
/// Where the outline and the plane already agree the blend comes out flat and invisible, so a block surrounded by level
/// roads needs no special case: it is the same construction with nothing to blend.
/// </summary>
public static class RoadBlockMesh
{
	/// <summary>Outline points that stray less than this off the line between their neighbours carry no shape.</summary>
	private const float SimplifyTolerance = 0.1f;

	/// <summary>How far off the line between its neighbours a point has to sit before it carries any shape at all.</summary>
	private const float StraightTolerance = 0.5f;

	/// <summary>
	/// How often the ramp widths are averaged along the outline. Enough to take the step out of a block that meets one
	/// road level and the next one well below it, not so much that one corner sets the width for the whole block.
	/// </summary>
	private const int SmoothingPasses = 2;

	/// <summary>Finest the surface is ever divided, whatever the ramp settings ask for.</summary>
	private const float MinimumSpacing = 32.0f;

	/// <summary>
	/// How far past the foot of the ramp a triangle still counts as part of it. Only the triangles that carry the blend
	/// are divided — the middle is flat, and flat needs no detail — and this margin is what keeps the two apart: on the
	/// far side of it the ground is the plane exactly, so where a divided triangle meets an undivided one they both lie
	/// on that plane and the join is flush.
	/// </summary>
	private const float RampBand = 1.35f;

	/// <summary>Ceilings on the dividing, so a block nobody looks at cannot cost the editor an afternoon.</summary>
	private const int MaximumPasses = 4;
	private const int MaximumTriangles = 6000;



	/// <summary>
	/// The block's ground, in <paramref name="_Origin"/>'s space. Null only when the outline is not a loop that can be
	/// filled at all, which leaves the block empty rather than covered by something folded through itself.
	/// </summary>
	public static PolygonMesh Build(RoadBlock _Block, RoadBlockPlane _Plane, Transform _Origin, Material _Material, float _TextureRepeat, float _MinRampWidth, float _MaxSlope, int _RampSegments)
	{
		var boundary = Simplify(_Block.Boundary);

		if (boundary.Count < 3)
			return null;

		var triangles = Triangulate(boundary);

		if (triangles is null)
			return null;

		var widths = SolveRampWidths(boundary, _Plane, _MinRampWidth, _MaxSlope);
		var spacing = MathF.Max(_MinRampWidth / Math.Max(1, _RampSegments), MinimumSpacing);

		var surface = new Surface(boundary, widths, _Plane, spacing, triangles);

		surface.Divide();

		var mesh = new PolygonMesh();
		var repeat = MathF.Max(1.0f, _TextureRepeat);

		var handles = new HalfEdgeMesh.VertexHandle[surface.Points.Count];
		var uvs = new Vector2[surface.Points.Count];

		for (var i = 0; i < surface.Points.Count; i++)
		{
			handles[i] = mesh.AddVertices(_Origin.PointToLocal(surface.Points[i]))[0];
			uvs[i] = new Vector2(surface.Points[i].x, surface.Points[i].y) / repeat;
		}

		AddSurface(mesh, _Material, handles, uvs, triangles);

		return mesh;
	}



	/// <summary>
	/// How far the ramp reaches in from every point of the outline. A single width for the whole block is what turns a
	/// big drop into a wall: the height difference to the middle is not the same all the way round — a block can meet one
	/// road level and the next one several hundred units below it — so the width has to come from the drop rather than
	/// the other way about. Each point gets whatever it needs to stay under <paramref name="_MaxSlope"/>, and no point
	/// gets less than the width that was asked for.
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

		// Neighbouring points can want very different widths — one corner of a block meets a road that has climbed away
		// while the next is still level. Easing the width along the outline keeps the foot of the ramp a curve rather
		// than a staircase.
		for (var pass = 0; pass < SmoothingPasses; pass++)
			SmoothWidths(widths);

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



	private static void AddSurface(PolygonMesh _Mesh, Material _Material, HalfEdgeMesh.VertexHandle[] _Handles, Vector2[] _Uvs, List<int> _Triangles)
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
	/// point every few dozen units because that is how finely the road was sampled, and every one of them costs every
	/// point of the surface another road to measure itself against.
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



	private static Vector2 GetNearestOnSegment(Vector2 _Point, Vector2 _From, Vector2 _To)
	{
		var line = _To - _From;
		var lengthSquared = line.LengthSquared;

		if (lengthSquared < 0.0001f)
			return _From;

		var t = (Vector2.Dot(_Point - _From, line) / lengthSquared).Clamp(0.0f, 1.0f);

		return _From + line * t;
	}



	private static Vector2 Flatten(Vector3 _Point) => new(_Point.x, _Point.y);



	/// <summary>
	/// Ear clipping over the block. Blocks are not all convex — a road cutting a corner off leaves an L — and this
	/// handles any outline that does not cross itself.
	/// Null when the loop cannot be worked through at all, which means it was not a simple loop after all.
	/// </summary>
	private static List<int> Triangulate(List<Vector3> _Polygon)
	{
		var triangles = new List<int>((_Polygon.Count - 2) * 3);
		var remaining = new List<int>(_Polygon.Count);

		for (var i = 0; i < _Polygon.Count; i++)
			remaining.Add(i);

		while (remaining.Count > 2)
		{
			if (TryClipEar(_Polygon, remaining, triangles))
				continue;

			// A point with nothing but straight line either side of it is no corner, so it can never be an ear. Once the
			// last real corner has been clipped a whole straight side can be all that is left, and dropping those points
			// costs no area and lets the loop finish.
			if (TryDropStraight(_Polygon, remaining))
				continue;

			return null;
		}

		return triangles;
	}



	private static bool TryClipEar(List<Vector3> _Polygon, List<int> _Remaining, List<int> _Triangles)
	{
		for (var i = 0; i < _Remaining.Count; i++)
		{
			var i0 = _Remaining[(i - 1 + _Remaining.Count) % _Remaining.Count];
			var i1 = _Remaining[i];
			var i2 = _Remaining[(i + 1) % _Remaining.Count];

			var a = _Polygon[i0];
			var b = _Polygon[i1];
			var c = _Polygon[i2];

			// Counter-clockwise, so a corner that turns left is convex and a candidate for an ear.
			if (Cross(b - a, c - b) <= 0.0f)
				continue;

			if (!IsEar(_Polygon, _Remaining, i0, i1, i2))
				continue;

			_Triangles.Add(i0);
			_Triangles.Add(i1);
			_Triangles.Add(i2);

			_Remaining.RemoveAt(i);

			return true;
		}

		return false;
	}



	private static bool TryDropStraight(List<Vector3> _Polygon, List<int> _Remaining)
	{
		for (var i = 0; i < _Remaining.Count; i++)
		{
			var a = Flatten(_Polygon[_Remaining[(i - 1 + _Remaining.Count) % _Remaining.Count]]);
			var b = Flatten(_Polygon[_Remaining[i]]);
			var c = Flatten(_Polygon[_Remaining[(i + 1) % _Remaining.Count]]);

			if ((b - GetNearestOnSegment(b, a, c)).Length > StraightTolerance)
				continue;

			_Remaining.RemoveAt(i);

			return true;
		}

		return false;
	}



	/// <summary>
	/// Whether the corner can be cut off without taking any of the block's outside with it. Only corners that turn back
	/// on themselves are ever in the way — a convex one cannot be caught inside an ear unless a reflex one is caught
	/// there too — and sitting exactly on the ear's edge counts as being in the way.
	/// That last part is the whole point of checking reflex corners on their own: a block between two parallel roads has
	/// whole rows of points on one line, and an ear that reaches across such a block has the far side's corners sitting
	/// exactly on its edge. Counted as clear, those ears cut the block open along the notch a road left in it.
	/// </summary>
	private static bool IsEar(List<Vector3> _Polygon, List<int> _Remaining, int _I0, int _I1, int _I2)
	{
		var a = _Polygon[_I0];
		var b = _Polygon[_I1];
		var c = _Polygon[_I2];

		for (var i = 0; i < _Remaining.Count; i++)
		{
			var index = _Remaining[i];

			if (index == _I0 || index == _I1 || index == _I2)
				continue;

			if (!IsReflex(_Polygon, _Remaining, i))
				continue;

			if (IsInsideTriangle(_Polygon[index], a, b, c))
				return false;
		}

		return true;
	}



	private static bool IsReflex(List<Vector3> _Polygon, List<int> _Remaining, int _At)
	{
		var previous = _Polygon[_Remaining[(_At - 1 + _Remaining.Count) % _Remaining.Count]];
		var current = _Polygon[_Remaining[_At]];
		var next = _Polygon[_Remaining[(_At + 1) % _Remaining.Count]];

		return Cross(current - previous, next - current) <= 0.0f;
	}



	private static bool IsInsideTriangle(Vector3 _Point, Vector3 _A, Vector3 _B, Vector3 _C)
	{
		return Cross(_B - _A, _Point - _A) >= 0.0f
			&& Cross(_C - _B, _Point - _B) >= 0.0f
			&& Cross(_A - _C, _Point - _C) >= 0.0f;
	}



	private static float Cross(Vector3 _A, Vector3 _B) => _A.x * _B.y - _A.y * _B.x;



	/// <summary>
	/// The block's ground while it is being worked out: the outline it is bounded by, the points it is made of, and the
	/// triangles between them. Starts as the outline filled in and nothing else, and divides itself down until the ramp
	/// has enough triangles under it to be a curve rather than a wedge.
	/// </summary>
	private sealed class Surface
	{
		/// <summary>Every point, outline first, each at the height the roads around it put it at.</summary>
		public List<Vector3> Points { get; }

		/// <summary>Indices into <see cref="Points"/>, three to a triangle.</summary>
		public List<int> Triangles { get; }

		private readonly List<Vector3> m_Boundary;
		private readonly float[] m_Widths;
		private readonly RoadBlockPlane m_Plane;
		private readonly float m_Spacing;

		/// <summary>How far each point stands from the roads, as a share of the ramp width there: 1 is the ramp's foot.</summary>
		private readonly List<float> m_Clearances = [];

		/// <summary>Points already made for an edge, so the triangles either side of it divide onto the same one.</summary>
		private readonly Dictionary<long, int> m_Midpoints = [];



		public Surface(List<Vector3> _Boundary, float[] _Widths, RoadBlockPlane _Plane, float _Spacing, List<int> _Triangles)
		{
			m_Boundary = _Boundary;
			m_Widths = _Widths;
			m_Plane = _Plane;
			m_Spacing = _Spacing;

			Points = new List<Vector3>(_Boundary);
			Triangles = _Triangles;

			// The outline's own points are the one place the ground is not blended at all: they sit on the kerb, at the
			// kerb's height, which is what makes the ground meet the road flush.
			for (var i = 0; i < _Boundary.Count; i++)
				m_Clearances.Add(0.0f);
		}



		/// <summary>
		/// Splits every triangle of the ramp into four until none of them has an edge longer than the ramp is stepped.
		/// Midpoints are shared between the triangles either side of an edge, so the surface stays closed however far
		/// this goes.
		/// </summary>
		public void Divide()
		{
			for (var pass = 0; pass < MaximumPasses && Triangles.Count < MaximumTriangles * 3; pass++)
			{
				var divided = new List<int>(Triangles.Count * 4);
				var any = false;

				for (var i = 0; i < Triangles.Count; i += 3)
				{
					var a = Triangles[i];
					var b = Triangles[i + 1];
					var c = Triangles[i + 2];

					if (!NeedsDividing(a, b, c))
					{
						divided.AddRange([a, b, c]);

						continue;
					}

					var ab = GetMidpoint(a, b);
					var bc = GetMidpoint(b, c);
					var ca = GetMidpoint(c, a);

					divided.AddRange([a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca]);

					any = true;
				}

				Triangles.Clear();
				Triangles.AddRange(divided);

				if (!any)
					return;
			}
		}



		private bool NeedsDividing(int _A, int _B, int _C)
		{
			if (m_Clearances[_A] > RampBand && m_Clearances[_B] > RampBand && m_Clearances[_C] > RampBand)
				return false;

			return GetLongestEdge(_A, _B, _C) > m_Spacing;
		}



		private float GetLongestEdge(int _A, int _B, int _C)
		{
			return MathF.Max(
				(Flatten(Points[_A]) - Flatten(Points[_B])).Length,
				MathF.Max(
					(Flatten(Points[_B]) - Flatten(Points[_C])).Length,
					(Flatten(Points[_C]) - Flatten(Points[_A])).Length));
		}



		private int GetMidpoint(int _A, int _B)
		{
			var key = _A < _B ? (long)_A << 32 | (uint)_B : (long)_B << 32 | (uint)_A;

			if (m_Midpoints.TryGetValue(key, out var existing))
				return existing;

			var middle = Vector3.Lerp(Points[_A], Points[_B], 0.5f);

			SampleOutline(Flatten(middle), out var distance, out var height, out var width);

			var clearance = distance / MathF.Max(width, 0.01f);
			var eased = MathF.Min(clearance, 1.0f);

			Points.Add(middle.WithZ(MathX.Lerp(height, m_Plane.SampleHeight(middle), eased * eased * (3.0f - 2.0f * eased))));
			m_Clearances.Add(clearance);
			m_Midpoints[key] = Points.Count - 1;

			return Points.Count - 1;
		}



		/// <summary>
		/// What the outline looks like from a point inside the block: how far away the nearest road is, what height the
		/// roads hold the ground to there, and how far in their ramps reach. Everything about the surface follows from
		/// these three.
		///
		/// The height and the width are taken from every part of the outline at once, each counting for its length over
		/// its distance squared, rather than from whichever road happens to be nearest. Nearest alone puts a step down
		/// the middle of any block whose roads are at different heights — either side of the line where the nearest road
		/// changes, the ground would be answering to a different one — and weighing them all lets one hand over to the
		/// next.
		/// </summary>
		private void SampleOutline(Vector2 _Point, out float _Distance, out float _Height, out float _Width)
		{
			_Distance = float.MaxValue;

			var height = 0.0f;
			var width = 0.0f;
			var total = 0.0f;

			for (var i = 0; i < m_Boundary.Count; i++)
			{
				var next = (i + 1) % m_Boundary.Count;

				var from = Flatten(m_Boundary[i]);
				var to = Flatten(m_Boundary[next]);

				var edge = to - from;

				if (edge.Length < 0.0001f)
					continue;

				var nearest = GetNearestOnSegment(_Point, from, to);
				var distance = (_Point - nearest).Length;
				var along = Vector2.Dot(nearest - from, edge) / edge.LengthSquared;

				var weight = edge.Length / MathF.Max(distance * distance, 0.0001f);

				height += MathX.Lerp(m_Boundary[i].z, m_Boundary[next].z, along) * weight;
				width += MathX.Lerp(m_Widths[i], m_Widths[next], along) * weight;
				total += weight;

				_Distance = MathF.Min(_Distance, distance);
			}

			_Height = total > 0.0f ? height / total : 0.0f;
			_Width = total > 0.0f ? width / total : 1.0f;
		}
	}
}
