using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>Everything the coast surface is built from, gathered so the builder takes one argument rather than a dozen.</summary>
public readonly struct RoadCoastSettings
{
	public RoadCoastProfile Profile { get; init; }

	/// <summary>The shoreline, counter-clockwise and in world space.</summary>
	public List<Vector3> Outline { get; init; }

	/// <summary>
	/// The holes the ground is not laid over: the road network's silhouettes, clockwise, already thinned out and checked.
	/// Prepared by the caller rather than here so the same outlines can be drawn when one of them is the reason nothing
	/// was built — which is the only way to see what went wrong with a shape this big.
	/// </summary>
	public List<List<Vector3>> Holes { get; init; }

	/// <summary>How many rings the descent from the land to the sea bed is stepped through.</summary>
	public int ProfileSteps { get; init; }

	/// <summary>How far past the foot of the slope the sea bed carries on, so it runs out under the water rather than ending in a rim.</summary>
	public float SeaExtent { get; init; }

	/// <summary>Longest edge the shoreline is resampled to, which is also the coast's resolution along its length.</summary>
	public float EdgeLength { get; init; }

	/// <summary>How far above the water the sand gives way to grass.</summary>
	public float SandHeight { get; init; }

	public Material SeabedMaterial { get; init; }
	public Material SandMaterial { get; init; }
	public Material GrassMaterial { get; init; }

	public float TextureRepeat { get; init; }
}

/// <summary>Why a coast could not be built. Reported rather than logged, and drawn on the outline that caused it.</summary>
public enum CoastMeshState
{
	Ok,

	/// <summary>An offset ring folded through itself — the shore is narrower than the profile is wide.</summary>
	ProfileTooWide,

	/// <summary>
	/// A road network outline crosses itself in plan view, so there is no inside to cut out of the ground. Two roads
	/// passing over each other do this: they never meet, so no junction squares them off, but their kerbs still overlap
	/// when the map is read from above.
	/// </summary>
	HullNotSimple,

	/// <summary>A road network outline stayed too detailed to thin out, and ear clipping is cubic in that detail.</summary>
	HullTooComplex,

	/// <summary>The holes could not be cut into the shore without crossing something.</summary>
	CannotBridgeHulls,

	/// <summary>The land between the beach and the roads is not a shape ear clipping could resolve.</summary>
	CannotTriangulate
}

/// <summary>
/// Builds the ground between the roads and the water. It is one surface in three parts, and they are split that way
/// because only one of them is curved:
///
/// The descent from the land to the sea bed is a set of rings, each the shoreline offset a little further inland or out,
/// lofted against its neighbour. Offsets of one loop keep a point for every point, so the rings loft against each other
/// with no correspondence to work out, and the profile is sampled per ring — which is where the shape of the beach is.
///
/// The flat land behind it is triangulated instead. It carries no curve, so it needs no interior points, which is what
/// makes ear clipping over a hole-bridged outline enough for it.
///
/// The two share their seam through one vertex cache, so the surface is continuous across the join rather than two
/// meshes touching.
/// </summary>
public static class RoadCoastMesh
{
	/// <summary>Rings thinner than this in plan carry no shape and only cost the loft a column of quads.</summary>
	private const float MinimumRingSpacing = 1.0f;

	/// <summary>Enough places to point at when a build refuses, without walking a badly broken outline to the end.</summary>
	private const int MaxReportedCrossings = 32;



	/// <summary>
	/// The coast surface in <paramref name="_Origin"/>'s space. Null on anything that would produce a folded or
	/// self-crossing shape, with <paramref name="_State"/> saying which — callers skip those rather than ship one.
	/// </summary>
	public static PolygonMesh Build(RoadCoastSettings _Settings, Transform _Origin, List<Vector3> _Crossings, out CoastMeshState _State)
	{
		_State = CoastMeshState.Ok;

		var outline = _Settings.Outline;

		if (outline.Count < 3)
		{
			_State = CoastMeshState.ProfileTooWide;
			return null;
		}

		var rings = BuildRings(_Settings, outline);

		if (rings is null)
		{
			_State = CoastMeshState.ProfileTooWide;
			return null;
		}

		var mesh = new PolygonMesh();
		var cache = new Dictionary<Vector3, HalfEdgeMesh.VertexHandle>();

		AddBand(mesh, cache, _Settings, _Origin, rings);

		// The innermost ring is where the beach has finished climbing, so it is also the edge the flat land starts on.
		if (!AddHinterland(mesh, cache, _Settings, _Origin, rings[^1], _Crossings, out _State))
			return null;

		return mesh;
	}



	/// <summary>
	/// The rings the surface is stepped through, from the sea bed inland. The outermost is pushed a long way out so the
	/// bed runs on under the water plane instead of ending at a visible rim; the rest step evenly across the profile's
	/// band, which is where the shore curve gets to say what the beach looks like.
	/// Null when a ring has folded through itself, which is a shoreline drawn tighter than the profile is wide.
	/// </summary>
	private static List<List<Vector3>> BuildRings(RoadCoastSettings _Settings, List<Vector3> _Outline)
	{
		var profile = _Settings.Profile;
		var steps = Math.Max(1, _Settings.ProfileSteps);

		var distances = new List<float>(steps + 2) { -(profile.SeaWidth + _Settings.SeaExtent) };

		for (var i = 0; i <= steps; i++)
			distances.Add(MathX.Lerp(-profile.SeaWidth, profile.BeachWidth, (float)i / steps));

		// Taken from the shoreline once and reused for every ring, so all of them come out with the same number of
		// points in the same order and loft against each other without any correspondence to solve.
		var counts = PolygonUtility.GetSubdivisionCounts(_Outline, _Settings.EdgeLength);

		var rings = new List<List<Vector3>>(distances.Count);

		for (var i = 0; i < distances.Count; i++)
		{
			// Rings that land on top of each other would only add degenerate quads to loft.
			if (i > 0 && distances[i] - distances[i - 1] < MinimumRingSpacing)
				continue;

			var offset = PolygonUtility.Offset(_Outline, distances[i]);

			// An inward offset eats the shape from every side at once, so a shoreline with less room than the beach is
			// wide comes back inside out — and it comes back as a simple, correctly wound loop, which is why the winding
			// and the crossing test are not enough on their own to catch it.
			if (!PolygonUtility.IsCounterClockwise(offset) || !PolygonUtility.IsSimple(offset) || !PolygonUtility.KeepsDirection(_Outline, offset))
				return null;

			// Subdivided only now that the offset is done. The extra points along an edge have no corner to offset
			// around, so putting them in first is what makes a ring cross itself at every corner of the shore.
			var ring = PolygonUtility.Subdivide(offset, counts);

			for (var j = 0; j < ring.Count; j++)
				ring[j] = ring[j].WithZ(profile.SampleHeight(ring[j], distances[i]));

			rings.Add(ring);
		}

		return rings.Count >= 2 ? rings : null;
	}



	private static void AddBand(PolygonMesh _Mesh, Dictionary<Vector3, HalfEdgeMesh.VertexHandle> _Cache, RoadCoastSettings _Settings, Transform _Origin, List<List<Vector3>> _Rings)
	{
		for (var ring = 0; ring < _Rings.Count - 1; ring++)
		{
			var outer = _Rings[ring];
			var inner = _Rings[ring + 1];

			for (var i = 0; i < outer.Count; i++)
			{
				var next = (i + 1) % outer.Count;

				var a = outer[i];
				var b = outer[next];
				var c = inner[next];
				var d = inner[i];

				var material = PickMaterial(_Settings, (a.z + b.z + c.z + d.z) * 0.25f);

				// The rings run counter-clockwise and each one is inside the last, so stepping along a ring and then
				// inwards winds the quad face up.
				MeshUtility.AddTexturedQuad(_Mesh, material,
					GetVertex(_Mesh, _Cache, _Origin, a), GetVertex(_Mesh, _Cache, _Origin, b),
					GetVertex(_Mesh, _Cache, _Origin, c), GetVertex(_Mesh, _Cache, _Origin, d),
					GetUv(_Settings, a), GetUv(_Settings, b), GetUv(_Settings, c), GetUv(_Settings, d));
			}
		}
	}



	/// <summary>
	/// The flat land between the beach and the roads. The hulls go in at the heights they were traced at rather than
	/// flattened onto the land plane, so the ground meets the kerbs exactly where they end — the transition is spread
	/// across the triangles instead of stepping at the join.
	/// </summary>
	private static bool AddHinterland(PolygonMesh _Mesh, Dictionary<Vector3, HalfEdgeMesh.VertexHandle> _Cache, RoadCoastSettings _Settings, Transform _Origin, List<Vector3> _Inner, List<Vector3> _Crossings, out CoastMeshState _State)
	{
		_State = CoastMeshState.Ok;

		var holes = new List<IReadOnlyList<Vector3>>(_Settings.Holes.Count);

		foreach (var hole in _Settings.Holes)
			holes.Add(hole);

		var attempt = new List<Vector3>(_Inner);
		var merged = holes.Count > 0 ? PolygonUtility.BridgeHoles(_Inner, holes, out attempt) : new List<Vector3>(_Inner);

		if (merged is null)
		{
			// The shape it got as far as building is the only thing that can say why. Its crossings are drawn, so a
			// failure here points at a place on the map rather than just naming itself.
			_Crossings.AddRange(PolygonUtility.FindCrossings(attempt, MaxReportedCrossings));

			_State = CoastMeshState.CannotBridgeHulls;
			return false;
		}

		var triangles = PolygonUtility.Triangulate(merged);

		if (triangles is null)
		{
			_Crossings.AddRange(PolygonUtility.FindCrossings(merged, MaxReportedCrossings));

			_State = CoastMeshState.CannotTriangulate;
			return false;
		}

		for (var i = 0; i < triangles.Count; i += 3)
		{
			var a = merged[triangles[i]];
			var b = merged[triangles[i + 1]];
			var c = merged[triangles[i + 2]];

			var material = PickMaterial(_Settings, (a.z + b.z + c.z) / 3.0f);

			MeshUtility.AddTexturedTriangle(_Mesh, material,
				GetVertex(_Mesh, _Cache, _Origin, a), GetVertex(_Mesh, _Cache, _Origin, b), GetVertex(_Mesh, _Cache, _Origin, c),
				GetUv(_Settings, a), GetUv(_Settings, b), GetUv(_Settings, c));
		}

		return true;
	}



	/// <summary>
	/// Which surface a face is, from how high it sits relative to the water. Doing it per face rather than by blending in
	/// a shader is what lets the sand follow the waterline exactly: the rings already break along it, because the
	/// waterline is where the profile crosses and the profile is what the rings are spaced by.
	/// </summary>
	private static Material PickMaterial(RoadCoastSettings _Settings, float _Height)
	{
		if (_Height < _Settings.Profile.WaterLevel)
			return _Settings.SeabedMaterial;

		return _Height < _Settings.Profile.WaterLevel + _Settings.SandHeight ? _Settings.SandMaterial : _Settings.GrassMaterial;
	}



	/// <summary>
	/// The handle for a position, shared across the whole build. The band and the land behind it meet on the innermost
	/// ring, and reusing the handles there is what makes that seam one surface rather than two edges touching.
	/// </summary>
	private static HalfEdgeMesh.VertexHandle GetVertex(PolygonMesh _Mesh, Dictionary<Vector3, HalfEdgeMesh.VertexHandle> _Cache, Transform _Origin, Vector3 _Point)
	{
		if (_Cache.TryGetValue(_Point, out var existing))
			return existing;

		var handle = _Mesh.AddVertices(_Origin.PointToLocal(_Point))[0];

		_Cache[_Point] = handle;

		return handle;
	}



	private static Vector2 GetUv(RoadCoastSettings _Settings, Vector3 _Point)
	{
		var repeat = MathF.Max(1.0f, _Settings.TextureRepeat);

		return new Vector2(_Point.x, _Point.y) / repeat;
	}
}
