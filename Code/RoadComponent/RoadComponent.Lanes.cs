using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>Travel direction of a single road lane, relative to the spline's start→end direction.</summary>
public enum LaneDirection
{
	Forward,
	Backward
}

public partial class RoadComponent
{
	/// <summary>
	/// The road's lanes in order across its width (−right edge → +right edge). Each entry is one lane plus its travel
	/// direction, so the list length IS the lane count. This is the source of truth: the line separators (and their
	/// RoadLineDefinition textures) are derived from it. Empty until first enabled, then seeded with a normal 2-lane road.
	/// </summary>
	[Property, Feature("General"), Category("Lanes"), Change] public LaneDirection[] Lanes { get; set; } = [];

	/// <summary>Flips every lane's direction at once — swaps which side traffic flows on (right-hand ↔ left-hand drive).</summary>
	[Property, Feature("General"), Category("Lanes")] public bool InvertDirection { get; set { field = value; IsDirty = true; } } = false;

	/// <summary>Number of lane-dividing lines: one between each pair of lanes (lanes − 1).</summary>
	public int TrafficLineCount => Math.Max(0, (Lanes?.Length ?? 1) - 1);



	/// <summary>
	/// The stretch across the road covered by the lanes that carry traffic INTO a junction on one side of it, measured
	/// along <see cref="RoadJunctionArm.Right"/> — already mirrored for an arm running back down the spline, so the span
	/// can be used as-is on either side. <paramref name="_Forward"/> is the arm's own direction: an arm leaving towards
	/// the spline's end is entered by the lanes travelling back down it.
	/// False when no lane arrives from that side, which is a one-way road only leaving the junction.
	/// </summary>
	public bool TryGetIncomingLaneSpan(bool _Forward, out float _From, out float _To)
	{
		_From = 0.0f;
		_To = 0.0f;

		if (Lanes is null || Lanes.Length == 0)
			return false;

		var incoming = _Forward ? LaneDirection.Backward : LaneDirection.Forward;
		var laneWidth = RoadWidth / Lanes.Length;
		var found = false;

		for (var i = 0; i < Lanes.Length; i++)
		{
			if (GetLaneDirection(i) != incoming)
				continue;

			var near = (i * laneWidth) - (RoadWidth * 0.5f);

			_From = found ? MathF.Min(_From, near) : near;
			_To = found ? MathF.Max(_To, near + laneWidth) : near + laneWidth;
			found = true;
		}

		if (!found)
			return false;

		// An arm running back down the spline sees the cross-section mirrored, so the span has to be flipped with it.
		if (!_Forward)
			(_From, _To) = (-_To, -_From);

		return true;
	}



	/// <summary>The travel direction lane <paramref name="_Index"/> actually has, with <see cref="InvertDirection"/> applied.</summary>
	public LaneDirection GetLaneDirection(int _Index)
	{
		if (Lanes is null || _Index < 0 || _Index >= Lanes.Length)
			return LaneDirection.Forward;

		if (!InvertDirection)
			return Lanes[_Index];

		return Lanes[_Index] == LaneDirection.Forward ? LaneDirection.Backward : LaneDirection.Forward;
	}



	private void OnLanesChanged(LaneDirection[] _OldValue, LaneDirection[] _NewValue)
	{
		if (_NewValue.Length > 0)
		{
			_NewValue[^1] = new LaneDirection();

			ResizeLineDefinitions(_NewValue.Length - 1);
		}
		else
		{
			ResizeLineDefinitions(0);
		}

		IsDirty = true;
	}



	/// <summary>
	/// Initialises <see cref="Lanes"/> the first time it's needed. A brand-new road defaults to a 2-lane (one each way)
	/// road; a road saved under the old "lines define the lane count" model is migrated to the equivalent lane list with
	/// the old direction split. Once <see cref="Lanes"/> holds anything it is never overwritten, so authored data is safe.
	/// </summary>
	public void EnsureLanes()
	{
		if (Lanes != null && Lanes.Length > 0)
			return;

		var count = (LineDefinitions != null && LineDefinitions.Length > 0) ? LineDefinitions.Length + 1 : 2;
		Lanes = BuildDefaultLanes(count);
		ResizeLineDefinitions(Lanes.Length - 1);
	}



	/// <summary>The legacy split: lanes shared as evenly as possible, the odd lane forward, forward lanes on the +right side.</summary>
	private static LaneDirection[] BuildDefaultLanes(int _Count)
	{
		_Count = Math.Max(1, _Count);
		var forwardCount = (_Count + 1) / 2;

		var lanes = new List<LaneDirection>(_Count);

		for (var k = 0; k < _Count; k++)
			lanes.Add(k >= _Count - forwardCount ? LaneDirection.Forward : LaneDirection.Backward);

		return lanes.ToArray();
	}



	/// <summary>Keeps the per-separator line array exactly one shorter than the lane count, preserving existing entries.</summary>
	private void ResizeLineDefinitions(int _Count)
	{
		_Count = Math.Max(0, _Count);

		var current = LineDefinitions?.Length ?? 0;

		if (current == _Count)
			return;

		var resized = new RoadLineDefinition[_Count];

		if (LineDefinitions != null)
			Array.Copy(LineDefinitions, resized, Math.Min(current, _Count));

		LineDefinitions = resized;
	}
}
