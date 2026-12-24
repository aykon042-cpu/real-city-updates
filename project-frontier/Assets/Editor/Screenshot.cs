using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class Screenshot
{
    public static void Capture()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/FrontierCounty.unity");
        var cam = Camera.main;
        cam.transform.position = new Vector3(-5f, 3.2f, -32f);
        cam.transform.LookAt(new Vector3(30f, 2f, -30f));
        int w = 1600, h = 900;
        var rt = new RenderTexture(w, h, 24);
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        System.IO.Directory.CreateDirectory("Builds");
        System.IO.File.WriteAllBytes("Builds/screenshot-frontier.png", tex.EncodeToPNG());
        Debug.Log("FRONTIER_SCREENSHOT_OK");
    }
}

public static class SceneAndShot
{
    public static void Run()
    {
        Bootstrap.BuildScene();
        Screenshot.Capture();
    }
}
