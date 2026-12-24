using UnityEditor;
using UnityEngine;

// Normal maps = tipo NormalMap; texturas sem compressao no Standalone
// (OpenGL do ambiente nao decodifica DXT/ASTC e mostra cinza).
// No Android mantem compressao normal (ETC2/ASTC do aparelho).
public static class FixImports
{
    public static void Fix()
    {
        foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets/Textures" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (!imp) continue;
            bool isNormal = path.Contains("_nor") || path.Contains("_normal");
            imp.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            var standalone = imp.GetPlatformTextureSettings("Standalone");
            standalone.overridden = true;
            standalone.format = TextureImporterFormat.RGBA32;
            imp.SetPlatformTextureSettings(standalone);
            imp.SaveAndReimport();
        }
        Debug.Log("REALCITY_IMPORTS_OK");
    }
}
