using UnityEngine;

/// <summary>
/// Marks the root that holds the city pipeline's FBX chunks (roads and buildings made in Blender from the road network
/// and its blocks). <see cref="RoadBlocks"/> ignores colliders under it, so regenerating the greybox lots doesn't see
/// the generated buildings as obstacles. Placed by the editor's City Pipeline.
/// </summary>
[DisallowMultipleComponent]
public class CityGenerated : MonoBehaviour
{
}
