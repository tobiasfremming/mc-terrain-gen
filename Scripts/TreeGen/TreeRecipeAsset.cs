using UnityEngine;

// A saved tree recipe (Marching Cubes / Tree Generator writes these).
[CreateAssetMenu(fileName = "TreeRecipe", menuName = "Marching Cubes/Tree Recipe")]
public class TreeRecipeAsset : ScriptableObject
{
    public TreeRecipe recipe = new TreeRecipe();
    public uint seed = 1u;
}
