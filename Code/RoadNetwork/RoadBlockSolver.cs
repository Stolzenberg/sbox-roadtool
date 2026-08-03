using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Finds the blocks enclosed by the road network. The network is a planar graph — junctions are its nodes and the open
/// stretches of road between them its edges — and a block is one of its faces, so nothing here is placed or authored:
/// draw a loop of roads and the ground inside it appears.
///
/// Every edge is walked from both sides. Arriving at a junction, the walk leaves along the next arm clockwise from the
/// one it came in on, which is the standard way to trace the faces of a planar graph and comes out with the inside of
/// the block on the left the whole way round. A dead end is not the end of a face: the walk wraps around the tip of the
/// road and carries on back down its far side.
/// The face that comes back clockwise is the one outside the whole network, and is returned as a
/// <see cref="RoadNetworkHull"/> rather than dropped — that outline is what the coast is built against.
/// </summary>
public static class RoadBlockSolver
{
	/// <summary>How far apart a run's end and a junction's cut may be and still be the same place, in spline distance.</summary>
	private const float ConnectEpsilon = 1.0f;

	/// <summary>Outline points closer together than this are the same point — a run ends exactly where the next fillet starts.</summary>
	private const float WeldDistance = 0.5f;

	/// <summary>Below this there is no block, only a sliver left over from two roads meeting at a hair's breadth.</summary>
	private const float MinimumArea = 10000.0f;

	private sealed class BlockEdge
	{
		public RoadComponent Road { get; init; }

		/// <summary>Outer edge of the road's left side over this run, in world space and in spline order.</summary>
		public Vector3[] Left { get; init; }
		public Vector3[] Right { get; init; }

		/// <summary>The junction the run starts at, and the index of its arm pointing back up the run. Null at a dead end.</summary>
		public RoadJunction FromJunction { get; init; }
		public int FromArmIndex { get; init; }

		public RoadJunction ToJunction { get; init; }
		public int ToArmIndex { get; init; }
	}

	/// <summary>
	/// One face as the walk came back with it, before it is known which kind it is. The sign of <see cref="Area"/> is
	/// the only thing that tells a block from the world outside it, so it is kept signed this far.
	/// </summary>
	private sealed class TracedFace
	{
		public List<Vector3> Boundary { get; init; }
		public List<RoadComponent> Roads { get; init; }
		public float Area { get; init; }
	}

	/// <summary>One side of one run: the block on its left, walked in the direction of travel.</summary>
	private sealed class BlockHalfEdge
	{
		public BlockEdge Edge { get; init; }
		public bool Forward { get; init; }
		public bool Visited { get; set; }

		/// <summary>The same run walked the other way — the far side of the road, and where a face goes at a dead end.</summary>
		public BlockHalfEdge Twin { get; set; }

		public RoadJunction TailJunction => Forward ? Edge.FromJunction : Edge.ToJunction;
		public int TailArmIndex => Forward ? Edge.FromArmIndex : Edge.ToArmIndex;

		public RoadJunction HeadJunction => Forward ? Edge.ToJunction : Edge.FromJunction;
		public int HeadArmIndex => Forward ? Edge.ToArmIndex : Edge.FromArmIndex;

		/// <summary>
		/// The outline this side contributes. Travelling with the spline the block is behind the left kerb; travelling
		/// against it the right kerb is the one on the left, and its points have to come back the other way round.
		/// </summary>
		public IEnumerable<Vector3> GetOutline()
		{
			if (Forward)
				return Edge.Left;

			var reversed = new Vector3[Edge.Right.Length];

			for (var i = 0; i < reversed.Length; i++)
				reversed[i] = Edge.Right[reversed.Length - 1 - i];

			return reversed;
		}
	}



	public static RoadNetworkFaces Solve(Scene _Scene, List<RoadJunction> _Junctions, float _MaxArea)
	{
		var faces = new RoadNetworkFaces { Blocks = [], Hulls = [] };

		if (!_Scene.IsValid())
			return faces;

		var halfEdges = BuildHalfEdges(_Scene, _Junctions);

		if (halfEdges.Count == 0)
			return faces;

		var leaving = new Dictionary<(RoadJunction, int), BlockHalfEdge>();

		foreach (var half in halfEdges)
		{
			if (half.TailJunction is not null)
				leaving[(half.TailJunction, half.TailArmIndex)] = half;
		}

		foreach (var half in halfEdges)
		{
			if (half.Visited)
				continue;

			var face = TraceFace(half, leaving);

			if (face is null)
				continue;

			// Clockwise means the walk went round the outside of a group of roads rather than round a block inside it.
			if (face.Area < 0.0f)
			{
				AddHull(faces.Hulls, face);
				continue;
			}

			if (face.Area < MinimumArea)
				continue;

			// Only blocks are capped: the hull of a whole city is larger than any block anyone would want meshed, and
			// dropping it would take the coast with it.
			if (_MaxArea > 0.0f && face.Area > _MaxArea)
				continue;

			faces.Blocks.Add(BuildBlock(face));
		}

		AssignKeys(faces.Blocks);

		return faces;
	}



	private static void AddHull(List<RoadNetworkHull> _Hulls, TracedFace _Face)
	{
		var area = -_Face.Area;

		if (area < MinimumArea)
			return;

		_Hulls.Add(new RoadNetworkHull
		{
			Boundary = _Face.Boundary,
			Center = GetCentroid(_Face.Boundary),
			Area = area
		});
	}



	/// <summary>
	/// Walks one face of the graph. Null when the walk runs out of somewhere to go, which is a network the arm matching
	/// could not make sense of rather than a shape worth filling.
	/// </summary>
	private static TracedFace TraceFace(BlockHalfEdge _Start, Dictionary<(RoadJunction, int), BlockHalfEdge> _Leaving)
	{
		var boundary = new List<Vector3>();
		var roads = new List<RoadComponent>();

		var current = _Start;

		while (true)
		{
			current.Visited = true;

			foreach (var point in current.GetOutline())
				AppendPoint(boundary, point);

			if (!roads.Contains(current.Edge.Road))
				roads.Add(current.Edge.Road);

			var next = GetNextHalfEdge(current, boundary, _Leaving);

			if (next is null)
				return null;

			if (next == _Start)
				break;

			// A well-formed graph never comes back to a half-edge another face already claimed. If it does, the topology
			// is not something we can make a face out of, so drop it rather than spin.
			if (next.Visited)
				return null;

			current = next;
		}

		return BuildFace(boundary, roads);
	}



	/// <summary>
	/// Where the walk goes next, and the outline it picks up on the way. At a junction that is the next arm clockwise
	/// from the one it arrived on, with the corner's fillet in between.
	/// At an open end it is this very run walked back the other way. A face does not stop at a dead end — it wraps
	/// around the tip of the road and comes back down the far side — and the two kerb-top points either side of that tip
	/// are consecutive on the outline, so the end cap falls out of the twin's first point without any geometry of its
	/// own. This is what lets the outer face close over a network whose roads run off the edge of the map.
	/// </summary>
	private static BlockHalfEdge GetNextHalfEdge(BlockHalfEdge _Current, List<Vector3> _Boundary, Dictionary<(RoadJunction, int), BlockHalfEdge> _Leaving)
	{
		var junction = _Current.HeadJunction;

		if (junction is null)
			return _Current.Twin;

		var arms = junction.Arms;
		var arrivedAt = _Current.HeadArmIndex;
		var leaveAlong = (arrivedAt - 1 + arms.Count) % arms.Count;

		if (leaveAlong != arrivedAt)
			AppendCorner(_Boundary, junction, arms[leaveAlong], arms[arrivedAt]);

		return _Leaving.TryGetValue((junction, leaveAlong), out var next) ? next : null;
	}



	/// <summary>
	/// The junction's fillet between the arm the walk leaves along and the one it arrived on. The junction builds its own
	/// rim counter-clockwise around itself, and the block wraps round the outside of that corner, so the same arc serves
	/// both — read backwards here.
	/// </summary>
	private static void AppendCorner(List<Vector3> _Boundary, RoadJunction _Junction, RoadJunctionArm _Left, RoadJunctionArm _Right)
	{
		var arc = RoadJunctionMesh.BuildCornerArc(_Junction, _Left, _Right);

		for (var i = arc.Count - 1; i >= 0; i--)
			AppendPoint(_Boundary, arc[i].OuterTop);
	}



	private static void AppendPoint(List<Vector3> _Boundary, Vector3 _Point)
	{
		if (_Boundary.Count > 0 && Vector3.DistanceBetween(_Boundary[^1], _Point) < WeldDistance)
			return;

		_Boundary.Add(_Point);
	}



	private static TracedFace BuildFace(List<Vector3> _Boundary, List<RoadComponent> _Roads)
	{
		// The loop closes on itself, so its last point can be the one it started from.
		if (_Boundary.Count > 1 && Vector3.DistanceBetween(_Boundary[0], _Boundary[^1]) < WeldDistance)
			_Boundary.RemoveAt(_Boundary.Count - 1);

		if (_Boundary.Count < 3)
			return null;

		return new TracedFace
		{
			Boundary = _Boundary,
			Roads = _Roads,
			Area = GetSignedArea(_Boundary)
		};
	}



	private static RoadBlock BuildBlock(TracedFace _Face)
	{
		return new RoadBlock
		{
			Boundary = _Face.Boundary,
			Roads = _Face.Roads,
			Center = GetCentroid(_Face.Boundary),
			Area = _Face.Area
		};
	}



	private static float GetSignedArea(List<Vector3> _Boundary)
	{
		var doubled = 0.0f;

		for (var i = 0; i < _Boundary.Count; i++)
		{
			var a = _Boundary[i];
			var b = _Boundary[(i + 1) % _Boundary.Count];

			doubled += a.x * b.y - b.x * a.y;
		}

		return doubled * 0.5f;
	}



	private static Vector3 GetCentroid(List<Vector3> _Boundary)
	{
		var sum = Vector3.Zero;

		foreach (var point in _Boundary)
			sum += point;

		return sum / _Boundary.Count;
	}



	private static List<BlockHalfEdge> BuildHalfEdges(Scene _Scene, List<RoadJunction> _Junctions)
	{
		var arms = BuildArmLookup(_Junctions);
		var halfEdges = new List<BlockHalfEdge>();

		foreach (var road in _Scene.GetAll<RoadComponent>())
		{
			if (!road.IsValid() || !road.Active)
				continue;

			// A road kept out of the junction solver is not a node of this graph at all — it never gets cut and never
			// meets anything. Walking it would strand it as an island face of its own, which the coast would then have
			// to punch a hole for: a decorative slip road turning into a lagoon. The junction solver skips these on the
			// same test, and the two have to agree or the faces stop matching the junctions they were traced through.
			if (road.ExcludeFromJunctions)
				continue;

			var left = road.GetOuterEdgeRuns(true);
			var right = road.GetOuterEdgeRuns(false);

			// Both sides come off the same runs, so anything else means the road changed underneath us mid-solve.
			if (left.Count != right.Count)
				continue;

			arms.TryGetValue(road, out var roadArms);

			for (var i = 0; i < left.Count; i++)
			{
				var from = FindArm(roadArms, left[i].From, true);
				var to = FindArm(roadArms, left[i].To, false);

				var edge = new BlockEdge
				{
					Road = road,
					Left = left[i].Points,
					Right = right[i].Points,
					FromJunction = from.Junction,
					FromArmIndex = from.ArmIndex,
					ToJunction = to.Junction,
					ToArmIndex = to.ArmIndex
				};

				var forward = new BlockHalfEdge { Edge = edge, Forward = true };
				var backward = new BlockHalfEdge { Edge = edge, Forward = false };

				forward.Twin = backward;
				backward.Twin = forward;

				halfEdges.Add(forward);
				halfEdges.Add(backward);
			}
		}

		return halfEdges;
	}



	/// <summary>
	/// Every arm in the network, grouped by the road it belongs to. An arm carries the distance along its road where the
	/// road resumes past the junction, which is exactly where a run of open road begins or ends — matching the two on
	/// that distance is what tells a run which junctions sit at its ends.
	/// </summary>
	private static Dictionary<RoadComponent, List<(RoadJunction Junction, int ArmIndex, RoadJunctionArm Arm)>> BuildArmLookup(List<RoadJunction> _Junctions)
	{
		var lookup = new Dictionary<RoadComponent, List<(RoadJunction, int, RoadJunctionArm)>>();

		foreach (var junction in _Junctions)
		{
			for (var i = 0; i < junction.Arms.Count; i++)
			{
				var arm = junction.Arms[i];

				if (!arm.Road.IsValid())
					continue;

				if (!lookup.TryGetValue(arm.Road, out var list))
				{
					list = [];
					lookup[arm.Road] = list;
				}

				list.Add((junction, i, arm));
			}
		}

		return lookup;
	}



	/// <summary>
	/// The junction sitting at one end of a run. An arm running towards the spline's end resumes the road at a higher
	/// distance, so it is the one a run starts at; an arm running back down the spline is the one a run ends at.
	/// </summary>
	private static (RoadJunction Junction, int ArmIndex) FindArm(List<(RoadJunction Junction, int ArmIndex, RoadJunctionArm Arm)> _Arms, float _Distance, bool _RunStart)
	{
		if (_Arms is null)
			return (null, 0);

		foreach (var entry in _Arms)
		{
			if (entry.Arm.Forward != _RunStart)
				continue;

			if (MathF.Abs(entry.Arm.CutSplineDistance - _Distance) <= ConnectEpsilon)
				return (entry.Junction, entry.ArmIndex);
		}

		return (null, 0);
	}



	/// <summary>
	/// Names every block after the roads that enclose it. Blocks sharing a set of roads — which a long road running past
	/// several of them can produce — are told apart by an ordinal over their position, so the naming stays put as long as
	/// the layout does.
	/// </summary>
	private static void AssignKeys(List<RoadBlock> _Blocks)
	{
		foreach (var group in _Blocks.GroupBy(BuildRoadKey))
		{
			var ordered = group.OrderBy(block => block.Center.x).ThenBy(block => block.Center.y).ToList();

			for (var i = 0; i < ordered.Count; i++)
				ordered[i].Key = ordered.Count > 1 ? $"{group.Key}#{i}" : group.Key;
		}
	}



	private static string BuildRoadKey(RoadBlock _Block)
	{
		var ids = _Block.Roads
			.Where(road => road.IsValid())
			.Select(road => road.GameObject.Id.ToString())
			.Distinct()
			.OrderBy(id => id);

		return string.Join("|", ids);
	}
}
