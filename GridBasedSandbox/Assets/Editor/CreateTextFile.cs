#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

public static class CreateTextFile
{
    [MenuItem("Assets/Create/New Text File", priority = 100)]
    private static void CreateNewTextFile()
    {
        // Get the path of the folder selected in the Project window
        string path = AssetDatabase.GetAssetPath(Selection.activeObject);
        
        // If nothing is selected, use the Assets root folder
        if (string.IsNullOrEmpty(path))
        {
            path = "Assets";
        }
        else if (!Directory.Exists(path))
        {
            path = Path.GetDirectoryName(path);
        }

        string fullPath = Path.Combine(path, "NewTextFile.txt");
        
        // Avoid overwriting if the file already exists
        int i = 0;
        string tempPath = fullPath;
        while (File.Exists(tempPath))
        {
            i++;
            tempPath = Path.Combine(path, $"NewTextFile {i}.txt");
        }
        fullPath = tempPath;

        File.WriteAllText(fullPath, "New text file created.");
        AssetDatabase.Refresh();
    }
}
#endif