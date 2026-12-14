using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Editor
{
    /// <summary>
    /// Headless WebGL build entry point, so the browser demo can be produced from CI or a
    /// terminal without opening the Editor:
    /// <code>
    /// Unity -quit -batchmode -nographics -projectPath Client \
    ///       -executeMethod Editor.WebGLBuilder.Build -buildOutput &lt;dir&gt;
    /// </code>
    /// </summary>
    public static class WebGLBuilder
    {
        private const string DefaultOutput = "Builds/WebGL";

        public static void Build()
        {
            var output = ArgValue("-buildOutput") ?? DefaultOutput;

            var scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                Fail("No enabled scenes in Build Settings.");
                return;
            }

            // Compression: gzip by default, because a plain static host can serve the
            // pre-compressed files with one fixed Content-Encoding header (see deploy/web/).
            // Pass -compression Brotli for hosts that negotiate it (Unity Play); Brotli is
            // roughly 25% smaller, which matters when an uploader caps the archive size.
            // Managed stripping stays Low. High was tried to shrink the upload and produced a
            // build that crashed at startup with "RuntimeError: table index is out of bounds":
            // the linker removed methods reached only indirectly, and link.xml covering Shared
            // does not protect Unity's own assemblies. Brotli is the safe way to reduce size.
            PlayerSettings.SetManagedStrippingLevel(UnityEditor.Build.NamedBuildTarget.WebGL,
                ManagedStrippingLevel.Low);

            var compression = ArgValue("-compression");
            PlayerSettings.WebGL.compressionFormat =
                string.Equals(compression, "Brotli", StringComparison.OrdinalIgnoreCase)
                    ? WebGLCompressionFormat.Brotli
                    : WebGLCompressionFormat.Gzip;
            PlayerSettings.WebGL.decompressionFallback = true;
            PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
            PlayerSettings.WebGL.dataCaching = true;

            Debug.Log($"Building WebGL player to '{output}' ({PlayerSettings.WebGL.compressionFormat}) " +
                      $"with scenes: {string.Join(", ", scenes)}");

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = output,
                target = BuildTarget.WebGL,
                targetGroup = BuildTargetGroup.WebGL,
                options = BuildOptions.None
            };

            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                foreach (var step in report.steps)
                {
                    foreach (var message in step.messages.Where(m => m.type is LogType.Error or LogType.Exception))
                    {
                        Debug.LogError($"[build] {message.content}");
                    }
                }

                Fail($"WebGL build {summary.result}: {summary.totalErrors} error(s).");
                return;
            }

            Debug.Log($"WebGL build succeeded: {summary.totalSize / (1024 * 1024)} MB in {summary.totalTime}.");
            EditorApplication.Exit(0);
        }

        private static string? ArgValue(string name)
        {
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, name);
            return index >= 0 && index < args.Length - 1 ? args[index + 1] : null;
        }

        private static void Fail(string message)
        {
            Debug.LogError(message);
            EditorApplication.Exit(1);
        }
    }
}
