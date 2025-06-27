using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(LevelGenerator))]
public class LevelGeneratorEditor : Editor
{
    private bool showDebugOptions = false;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        LevelGenerator generator = (LevelGenerator)target;

        GUILayout.Space(15);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Generate Level", GUILayout.Height(30)))
        {
            Undo.RecordObject(generator, "Generate Level");
            generator.GenerateLevel(0);
            EditorUtility.SetDirty(generator);
        }

        if (GUILayout.Button("Clear Level", GUILayout.Height(30)))
        {
            Undo.RecordObject(generator, "Clear Level");
            generator.ClearAllTilemaps();
            EditorUtility.SetDirty(generator);
        }
        EditorGUILayout.EndHorizontal();

        // Debug foldout
        showDebugOptions = EditorGUILayout.Foldout(showDebugOptions, "Debug Options");
        if (showDebugOptions)
        {
            EditorGUI.indentLevel++;
            if (GUILayout.Button("Print Level Info"))
            {
                Debug.Log($"Level length: {generator.levelLength} tiles");
                Debug.Log($"Ground tiles count: {generator.groundTiles.Count}");
            }
            EditorGUI.indentLevel--;
        }
    }
}