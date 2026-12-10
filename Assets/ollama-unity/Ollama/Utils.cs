using System;
using System.Diagnostics;

namespace ollama
{
    public static partial class Ollama
    {
        /// <summary>Subscribe to this Event to know when a Streaming response is finished</summary>
        public static Action OnStreamFinished;

        public const int UnloadImmediately = 0;
        public const int LoadForever = -1;

        /// <summary>Runs "ollama list" (editor menu). The app checks the server with <see cref="Version"/> instead.</summary>
        public static void Launch()
        {
            try
            {
                using var ollama = new Process();
                ollama.StartInfo.FileName = "ollama";
                ollama.StartInfo.Arguments = "list";
                ollama.StartInfo.CreateNoWindow = true;
                ollama.StartInfo.UseShellExecute = false;
                ollama.Start();
                ollama.WaitForExit(5000);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Ollama] cannot run ollama: {e.Message}");
            }
        }

        /// <summary>The max streaming iterations to handle server issues</summary>
        private const int MaxIterations = 65536;
    }
}
