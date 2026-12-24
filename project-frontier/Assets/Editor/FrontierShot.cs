using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Screenshot válido da cena atual (editor, headless): câmera elevada
// sobre a orla olhando cidade + mar, névoa desligada só para a foto.
public static class FrontierShot
{
    public static void Capture()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/FrontierCounty.unity");
        RenderSettings.fog = false;
        RenderSettings.ambientIntensity = 2.6f;
        var sun = GameObject.Find("Sun");
        if (sun)
        {
            sun.transform.rotation = Quaternion.Euler(48f, -25f, 0f);
            var l = sun.GetComponent<Light>();
            if (l) l.intensity = 4.5f;
        }
        var camGo = new GameObject("ShotCamera");
        var cam = camGo.AddComponent<Camera>();
        cam.fieldOfView = 55f;
        cam.farClipPlane = 1200f;
        cam.transform.position = new Vector3(-30f, 9f, -70f);
        cam.transform.LookAt(new Vector3(45f, 6f, 20f));
        int w = 1600, h = 900;
        var rt = new RenderTexture(w, h, 24);
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        System.IO.Directory.CreateDirectory("Builds");
        System.IO.File.WriteAllBytes("Builds/screenshot-agora.png", tex.EncodeToPNG());
        Debug.Log("FRONTIER_SHOT_OK");
    }
}
