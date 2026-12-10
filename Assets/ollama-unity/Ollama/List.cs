using System.Threading.Tasks;
using UnityEngine;

namespace ollama
{
    public static partial class Ollama
    {
        /// <summary>
        /// Return a list of all locally available models <br/>
        /// Use <see cref="Model.ModelDetail.families">families</see> to determine if a model is multimodal
        /// </summary>
        /// <returns>an array of <see cref="Model">Ollama.Model</see></returns>
        public static async Task<Model[]> List()
        {
            using var cts = new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(5));
            var response = await GetRequest<Response.List>(Endpoints.LIST, cts.Token);
            if (response == null)
            {
                if (LastError == null) LastError = $"Ollama at {Server.TrimEnd('/')} does not answer";
                Debug.LogWarning($"[Ollama] cannot list the models: {LastError}");
                return null;
            }
            return response.models;
        }
    }
}
