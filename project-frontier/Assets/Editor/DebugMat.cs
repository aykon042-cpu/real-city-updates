using UnityEditor;
using UnityEngine;
public static class DebugMat
{
    public static void Run()
    {
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/facade_real_0_diff.jpg");
        Debug.Log("DBG_TEX " + (t ? t.name + " " + t.width + "x" + t.height : "NULL"));
        var m = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Mat2.mat");
        Debug.Log("DBG_MAT2 " + (m ? m.shader.name + " base=" + (m.GetTexture("_BaseMap") ? m.GetTexture("_BaseMap").name : "NULL") + " color=" + m.GetColor("_BaseColor") : "NULL"));
        foreach (var guid in AssetDatabase.FindAssets("t:Material", new[]{"Assets/Materials"}))
        {
            var mm = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            var bt = mm.GetTexture("_BaseMap");
            Debug.Log("DBG_M " + mm.name + " tex=" + (bt ? bt.name : "NULL"));
        }
    }
}
