using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Sits on a generated junction and is the only part of it worth editing by hand. The mesh underneath is thrown away
/// and rebuilt whenever a road moves, so the object survives a rebuild purely to carry <see cref="CornerSetbackOverride"/>
/// across it — matched back up by <see cref="JunctionKey"/>. Adding it yourself does nothing; the network owns these.
/// </summary>
[Icon("hub")]
public sealed class RoadJunctionComponent : Component, Component.ExecuteInEditor
{
	/// <summary>The roads that meet here, so the network can hand this object's override back to the same junction after a re-solve.</summary>
	[Property, ReadOnly, Feature("Junction", Icon = "hub", Tint = EditorTint.Green)]
	public string JunctionKey { get; set; }

	[Property, ReadOnly, Feature("Junction")]
	public int ArmCount { get; set; }

	/// <summary>How far past its block tips this junction alone sets its arms back. 0 falls back to the network's setback.</summary>
	[Property(Title = "Corner Setback"), Feature("Junction"), Range(0.0f, 2000.0f)]
	public float CornerSetbackOverride
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	} = 0.0f;

	/// <summary>
	/// The arm geometry the current mesh was built from. Dragging a road re-solves the whole network every frame, but
	/// most junctions in a scene come out identical — comparing this is what stops them all being rebuilt anyway.
	/// Deliberately not serialized: a freshly loaded scene has no mesh to trust, so it should rebuild.
	/// </summary>
	private float[] m_MeshSignature;

	/// <summary>
	/// The line assets the current mesh was drawn with, one per arm. Kept apart from the numeric signature because
	/// swapping one marking asset for another changes nothing measurable — there is no number to compare, only the
	/// reference itself.
	/// </summary>
	private RoadLineDefinition[] m_MeshLineDefinitions;



	public bool NeedsRebuild(float[] _Signature, RoadLineDefinition[] _LineDefinitions)
	{
		if (m_MeshSignature is null || m_MeshSignature.Length != _Signature.Length)
			return true;

		for (var i = 0; i < _Signature.Length; i++)
		{
			if (!m_MeshSignature[i].AlmostEqual(_Signature[i]))
				return true;
		}

		if (m_MeshLineDefinitions is null || m_MeshLineDefinitions.Length != _LineDefinitions.Length)
			return true;

		for (var i = 0; i < _LineDefinitions.Length; i++)
		{
			if (m_MeshLineDefinitions[i] != _LineDefinitions[i])
				return true;
		}

		return false;
	}



	public void MarkBuilt(float[] _Signature, RoadLineDefinition[] _LineDefinitions)
	{
		m_MeshSignature = _Signature;
		m_MeshLineDefinitions = _LineDefinitions;
	}
}
