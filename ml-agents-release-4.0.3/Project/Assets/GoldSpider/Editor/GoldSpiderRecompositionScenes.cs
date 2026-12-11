using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GoldSpider.Editor
{
    public static class GoldSpiderRecompositionScenes
    {
        [MenuItem("Tools/Gold Spider/Recomposition/4 arenas")]
        public static void OpenFour() => Open(4);
        [MenuItem("Tools/Gold Spider/Recomposition/8 arenas")]
        public static void OpenEight() => Open(8);

        public static void Open(int count)
        {
            if (count != 4 && count != 8) throw new ArgumentOutOfRangeException(nameof(count));
            if (EditorApplication.isPlayingOrWillChangePlaymode || Enumerable.Range(0,SceneManager.sceneCount).Any(i=>SceneManager.GetSceneAt(i).isDirty))
                throw new InvalidOperationException("Stop Play and save the open scenes first.");
            string dest = $"Assets/GoldSpider/Scenes/GoldSpiderRecomposition{count}.unity";
            if (File.Exists(dest)) { EditorSceneManager.OpenScene(dest); return; }
            // Work on a new copy with the trained experiment's saved reward and physics settings.
            if (!AssetDatabase.CopyAsset(GoldSpiderScene.SmallPlayerPath, dest)) throw new IOException(dest);
            var scene = EditorSceneManager.OpenScene(dest);
            var agents = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<GoldSpiderTrainingAgent>()).OrderBy(a => a.ArenaIndex).ToList();
            if (agents.Count != 4 || !agents.Select(a=>a.ArenaIndex).SequenceEqual(Enumerable.Range(0,4)))
                throw new InvalidOperationException("Expected four independent source arenas.");
            var player = scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<GoldSpiderSmallPlayerSettings>()).Single();
            player.gameObject.AddComponent<GoldSpiderRecomposition>();
            int columns=count/2;
            for (int i=0;i<count;i++)
            {
                var root=i<4 ? agents[i].transform.root.gameObject : UnityEngine.Object.Instantiate(agents[i-4].transform.root.gameObject);
                root.name="Arena "+(i+1);
                root.transform.position=new Vector3(256*(i%columns),0,256*(i/columns));
                var cam=root.GetComponentInChildren<Camera>();
                cam.tag=i==0 ? "MainCamera" : "Untagged";
                cam.rect=new Rect((float)(i%columns)/columns, (1-i/columns)*.5f, 1f/columns,.5f);
                root.GetComponentInChildren<GoldSpiderTrainingAgent>().ConfigureArena(i,cam);
            }
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Failed to save "+dest);
        }
    }
}

