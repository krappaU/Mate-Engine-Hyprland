using UnityEditor;
using UnityEditor.Callbacks;
using System.IO;
using UnityEngine;

public abstract class PostBuildCopy
{
    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), System.StringComparison.Ordinal);

    [PostProcessBuild]
    public static void OnPostprocessBuild(BuildTarget target, string pathToBuiltProject)
    {
        string buildDir = Path.GetDirectoryName(pathToBuiltProject);

        string launcherScript = Path.Combine(Directory.GetCurrentDirectory(), "launch.sh");
        string installerScript = Path.Combine(Directory.GetCurrentDirectory(), "install.sh");
        
        if (buildDir != null)
        {
            // clips that may not be published (PrivateClips) are in this build: packaging/build-packages.sh refuses it
            string marker = Path.Combine(buildDir, "PRIVATE_CLIPS_DO_NOT_PUBLISH");
            if (AssetDatabase.IsValidFolder("Assets/Private"))
            {
                File.WriteAllText(marker, "This build has animations that may not be published (Assets/Private): for your own use only.\n");
                Debug.LogWarning("This build has the clips in Assets/Private: don't publish it.");
            }
            else if (File.Exists(marker)) File.Delete(marker);

            string scriptDestination = Path.Combine(buildDir, "launch.sh");
            
            // building into the project folder: copying a file onto itself empties it
            if (SamePath(launcherScript, scriptDestination))
                Debug.Log("Build folder is the project folder; launch.sh is already there.");
            else if (File.Exists(launcherScript))
            {
                File.Copy(launcherScript, scriptDestination, true);
                Debug.Log("Copied launch.sh to build folder.");
            }
            else
            {
                Debug.LogError("Looks like you forgot to put a extra but important script to launch the game!");
            }
            
            scriptDestination = Path.Combine(buildDir, "..", "install.sh");
            
            if (SamePath(installerScript, scriptDestination))
                Debug.Log("install.sh is already in place.");
            else if (File.Exists(installerScript))
            {
                File.Copy(installerScript, scriptDestination, true);
                Debug.Log("Copied install.sh outside the build folder.");
            }
            else
            {
                Debug.LogError("Looks like you forgot to put a extra but important script to install the game!");
            }
        }
    }
}
