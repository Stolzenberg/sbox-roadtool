using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>A stretch of a road's spline, in distance along it, that a junction has claimed. The road builds no surface there.</summary>
public readonly struct RoadJunctionGap
{
	public float From { get; init; }
	public float To { get; init; }
}

/// <summary>
/// Everything about a road that can move a junction. <see cref="RoadNetworkComponent"/> keeps the last one it solved
/// per road and re-solves when any of them differs — a plain equality check, so it also catches the cases no dirty flag
/// covers, like the road's GameObject being dragged around without its spline ever changing.
/// </summary>
public readonly struct RoadJunctionState : IEquatable<RoadJunctionState>
{
	public int SplineVersion { get; init; }
	public Transform WorldTransform { get; init; }
	public float RoadWidth { get; init; }
	public float SidewalkWidth { get; init; }
	public float SidewalkHeight { get; init; }
	public bool Excluded { get; init; }

	public bool Equals(RoadJunctionState _Other)
	{
		return SplineVersion == _Other.SplineVersion
			&& WorldTransform.Position == _Other.WorldTransform.Position
			&& WorldTransform.Rotation == _Other.WorldTransform.Rotation
			&& WorldTransform.Scale == _Other.WorldTransform.Scale
			&& RoadWidth == _Other.RoadWidth
			&& SidewalkWidth == _Other.SidewalkWidth
			&& SidewalkHeight == _Other.SidewalkHeight
			&& Excluded == _Other.Excluded;
	}

	public override bool Equals(object _Other) => _Other is RoadJunctionState state && Equals(state);

	public override int GetHashCode() => SplineVersion;
}

public partial class RoadComponent
{
	/// <summary>
	/// Keeps this road out of the automatic junction solver entirely: it never forms an intersection with anything it
	/// crosses and never gets cut. The escape hatch for the cases the height check gets wrong — a ramp that climbs away
	/// from the road it passes over, say — and for decorative roads that shouldn't be part of the network.
	/// </summary>
	[Property(Title = "Exclude From Junctions"), Feature("General"), Category("Junctions")]
	public bool ExcludeFromJunctions { get; set { field = value; IsDirty = true; } } = false;

	/// <summary>
	/// The stretches this road's surfaces skip, sorted and non-overlapping. Solved by <see cref="RoadNetworkComponent"/>
	/// every time the network changes, never serialized — an intersection is derived from where the splines lie, so
	/// persisting it would only give us a second source of truth to keep in sync.
	/// </summary>
	public IReadOnlyList<RoadJunctionGap> JunctionGaps => m_JunctionGaps;

	private readonly List<RoadJunctionGap> m_JunctionGaps = [];

	private int m_SplineVersion;

	private Transform[] m_WorldFrames;
	private RoadJunctionState m_WorldFramesState;

	public bool HasSidewalkSurface => HasSidewalk;
	public float SidewalkCurbBevel => SidewalkBevel;
	public Material RoadSurfaceMaterial => RoadMaterial;
	public Material SidewalkSurfaceMaterial => SidewalkMaterial;
	public float RoadSurfaceTextureRepeat => RoadTextureInchesPerRepeat;
	public float SidewalkSurfaceTextureRepeat => SidewalkTextureRepeat;
	public float LineSurfaceOffset => LinesOffset;

	public RoadJunctionState JunctionState => new()
	{
		SplineVersion = m_SplineVersion,
		WorldTransform = WorldTransform,
		RoadWidth = RoadWidth,
		SidewalkWidth = HasSidewalk ? SidewalkWidth : 0.0f,
		SidewalkHeight = HasSidewalk ? SidewalkHeight : 0.0f,
		Excluded = ExcludeFromJunctions
	};

	/// <summary>Half the paved width including the sidewalk — how far the road's geometry reaches out from its centerline.</summary>
	public float TotalHalfWidth => RoadWidth * 0.5f + (HasSidewalk ? SidewalkWidth : 0.0f);



	/// <summary>
	/// Hands the solved gaps to the road. Returns true when they actually changed — the caller only marks the road for
	/// a rebuild then, because rebuilding on every solve would keep the road permanently dirty and re-trigger the solve.
	/// </summary>
	public bool SetJunctionGaps(List<RoadJunctionGap> _Gaps)
	{
		if (AreGapsEqual(_Gaps))
			return false;

		m_JunctionGaps.Clear();
		m_JunctionGaps.AddRange(_Gaps);

		IsDirty = true;

		return true;
	}



	/// <summary>
	/// Centerline frames in world space at the road's own mesh precision — what the solver intersects and samples.
	/// Cached until the road changes, because the solver asks every road for these on every frame of a drag. Treat the
	/// result as read-only; it is the live cache, not a copy.
	/// </summary>
	public Transform[] GetWorldFrames()
	{
		var state = JunctionState;

		if (m_WorldFrames is not null && m_WorldFramesState.Equals(state))
			return m_WorldFrames;

		GetSplineFrameData(out var frames, out _);

		var transform = WorldTransform;

		for (var i = 0; i < frames.Length; i++)
			frames[i] = transform.ToWorld(frames[i]);

		m_WorldFrames = frames;
		m_WorldFramesState = state;

		return m_WorldFrames;
	}



	/// <summary>
	/// A world-space frame at an arbitrary distance along the spline, interpolated from <see cref="GetWorldFrames"/>.
	/// The junction mesh takes its arm cross-sections from here so they land on exactly the same surface the road's own
	/// strip ends on — see <see cref="SampleFrameAtDistance"/> for why interpolating beats resampling the curve.
	/// </summary>
	public Transform GetWorldFrameAtDistance(Transform[] _WorldFrames, float _Distance)
	{
		if (_WorldFrames.Length < 2)
			return WorldTransform;

		return SampleFrameAtDistance(_WorldFrames, Spline.Length / (_WorldFrames.Length - 1), _Distance);
	}



	/// <summary>
	/// The parts of [<paramref name="_From"/>, <paramref name="_To"/>] no junction has claimed, in distance along the
	/// spline. Props placed at intervals — lampposts, for one — space themselves over each of these separately instead of
	/// over the whole spline, so nothing ends up standing in the middle of an intersection.
	/// </summary>
	public List<(float From, float To)> GetOpenStretches(float _From, float _To)
	{
		var open = new List<(float From, float To)>();
		var cursor = _From;

		foreach (var gap in m_JunctionGaps)
		{
			if (gap.To <= cursor)
				continue;

			if (gap.From >= _To)
				break;

			if (gap.From > cursor)
				open.Add((cursor, gap.From));

			cursor = MathF.Max(cursor, gap.To);
		}

		if (cursor < _To)
			open.Add((cursor, _To));

		return open;
	}



	private RoadJunctionGap? FindJunctionGapAt(float _Distance)
	{
		foreach (var gap in m_JunctionGaps)
		{
			if (_Distance > gap.From && _Distance < gap.To)
				return gap;
		}

		return null;
	}



	private RoadJunctionGap? FindJunctionGapEndingBefore(float _Distance)
	{
		RoadJunctionGap? closest = null;

		foreach (var gap in m_JunctionGaps)
		{
			if (gap.To > _Distance)
				continue;

			if (closest is null || gap.To > closest.Value.To)
				closest = gap;
		}

		return closest;
	}



	private bool AreGapsEqual(List<RoadJunctionGap> _Gaps)
	{
		if (_Gaps.Count != m_JunctionGaps.Count)
			return false;

		for (var i = 0; i < _Gaps.Count; i++)
		{
			if (!_Gaps[i].From.AlmostEqual(m_JunctionGaps[i].From) || !_Gaps[i].To.AlmostEqual(m_JunctionGaps[i].To))
				return false;
		}

		return true;
	}



	private void BumpSplineVersion()
	{
		m_SplineVersion++;
	}
}
