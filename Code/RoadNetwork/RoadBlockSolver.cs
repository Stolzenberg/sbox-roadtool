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
/// the block on the left the whole way round. The outer face — the rest of the world — falls out as the one that comes
/// back clockwise, and is dropped on its negative area.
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

	/// <summary>One side of one run: the block on its left, walked in the direction of travel.</summary>
	private sealed class BlockHalfEdge
	{
		public BlockEdge Edge { get; init; }
		public bool Forward { get; init; }
		public bool Visited { get; set; }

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



	public static List<RoadBlock> Solve(Scene _Scene, List<RoadJunction> _Junctions, float _MaxArea)
	{
		var blocks = new List<RoadBlock>();

		if (!_Scene.IsValid() || _Junctions.Count == 0)
			return blocks;

		var halfEdges = BuildHalfEdges(_Scene, _Junctions);

		if (halfEdges.Count == 0)
			return blocks;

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

			var block = TraceFace(half, leaving);

			if (block is null || block.Area < MinimumArea)
				continue;

			if (_MaxArea > 0.0f && block.Area > _MaxArea)
				continue;

			blocks.Add(block);
		}

		AssignKeys(blocks);

		return blocks;
	}



	/// <summary>
	/// Walks one face. Returns null the moment it runs into an open end: a block only exists where the roads close a
	/// loop, and the edge of the map is void by design rather than something to guess a boundary for.
	/// </summary>
	private static RoadBlock TraceFace(BlockHalfEdge _Start, Dictionary<(RoadJunction, int), BlockHalfEdge> _Leaving)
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

			var junction = current.HeadJunction;

			if (junction is null)
				return null;

			var arms = junction.Arms;
			var arrivedAt = current.HeadArmIndex;
			var leaveAlong = (arrivedAt - 1 + arms.Count) % arms.Count;

			if (leaveAlong != arrivedAt)
				AppendCorner(boundary, junction, arms[leaveAlong], arms[arrivedAt]);

			if (!_Leaving.TryGetValue((junction, leaveAlong), out var next))
				return null;

			if (next == _Start)
				break;

			// A well-formed graph never comes back to a half-edge another face already claimed. If it does, the topology
			// is not something we can make a block out of, so drop it rather than spin.
			if (next.Visited)
				return null;

			current = next;
		}

		return BuildBlock(boundary, roads);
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



	private static RoadBlock BuildBlock(List<Vector3> _Boundary, List<RoadComponent> _Roads)
	{
		// The loop closes on itself, so its last point can be the one it started from.
		if (_Boundary.Count > 1 && Vector3.DistanceBetween(_Boundary[0], _Boundary[^1]) < WeldDistance)
			_Boundary.RemoveAt(_Boundary.Count - 1);

		if (_Boundary.Count < 3)
			return null;

		var area = GetSignedArea(_Boundary);

		// Clockwise means we just walked round the outside of the whole network — that face is the rest of the world.
		if (area <= 0.0f)
			return null;

		return new RoadBlock
		{
			Boundary = _Boundary,
			Roads = _Roads,
			Center = GetCentroid(_Boundary),
			Area = area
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

				halfEdges.Add(new BlockHalfEdge { Edge = edge, Forward = true });
				halfEdges.Add(new BlockHalfEdge { Edge = edge, Forward = false });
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
