using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// The silhouette of everything the roads occupy, seen from outside. It is the face the block walk comes back clockwise
/// on — the rest of the world — and there is one per connected group of roads, so a city with an outlying district has
/// two of them.
/// <see cref="Boundary"/> is kept in the clockwise order it was traced in, which is already the winding a hole wants in
/// a ring polygon: the coast is the ground between an authored shoreline and these.
/// Purely derived, like everything else the solver returns.
/// </summary>
public sealed class RoadNetworkHull
{
	public List<Vector3> Boundary { get; init; } = [];

	public Vector3 Center { get; set; }

	/// <summary>Area in plan view. Positive — the face is clockwise, so this is its magnitude.</summary>
	public float Area { get; set; }
}

/// <summary>
/// What one pass of <see cref="RoadBlockSolver"/> found: the ground the roads enclose, and the outline of the ground
/// they do not. Both fall out of the same walk over the network's faces, so they are solved together rather than by two
/// passes that could disagree about where a kerb is.
/// </summary>
public readonly struct RoadNetworkFaces
{
	public List<RoadBlock> Blocks { get; init; }
	public List<RoadNetworkHull> Hulls { get; init; }
}
