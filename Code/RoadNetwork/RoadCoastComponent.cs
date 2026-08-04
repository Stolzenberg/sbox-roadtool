using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Sits on the baked coast surface. Unlike a block, the coast is not rebuilt behind your back — it is one mesh over the
/// whole map and is built when asked, so this object is where it lives rather than a cache of it. Adding it yourself
/// does nothing; the network owns it.
/// </summary>
[Icon("waves")]
public sealed class RoadCoastComponent : Component, Component.ExecuteInEditor
{
	/// <summary>
	/// Keeps the surface from being replaced when the coast is built again, so a mesh edited with the mapping tool
	/// survives. The same escape hatch the road's own surfaces have.
	/// </summary>
	[Property(Title = "🔒 Locked"), Feature("Coast", Icon = "waves", Tint = EditorTint.Blue)]
	public bool IsLocked { get; set; } = false;
}
