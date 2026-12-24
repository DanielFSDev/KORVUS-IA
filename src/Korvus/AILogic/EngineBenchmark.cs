using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Korvus.AILogic
{

    internal static class EngineBenchmark
    {
        public const string CliFlag = "--engine-benchmark";

        private const int DefaultImageSize = 640;
        private const int WarmupInferences = 8;
        private static readonly TimeSpan TimedWindow = TimeSpan.FromSeconds(4);

        public static void RunHeadlessAndExit(Application app, string outputPath)
        {
            int exitCode;
            try
            {
                double avgMs = Run();
                WriteResult(outputPath, avgMs.ToString("F4", CultureInfo.InvariantCulture));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                WriteResult(outputPath, "FAIL " + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
                exitCode = 2;
            }

            app.Shutdown(exitCode);
        }

        private static double Run()
        {
            string modelPath = FindBenchmarkModel();

            using OnnxModelLoadResult loaded = OnnxModelSessionFactory.Load(modelPath, useAccelerator: true);
            InferenceSession session = loaded.Session;

            var firstInput = session.InputMetadata.First();
            string inputName = firstInput.Key;
            int[] dims = BuildInputDimensions(firstInput.Value.Dimensions);

            long total = 1;
            foreach (int d in dims) total *= d;

            var data = new float[total];
            var tensor = new DenseTensor<float>(data, dims);
            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
            IReadOnlyCollection<string> outputNames = loaded.OutputNames;

            for (int i = 0; i < WarmupInferences; i++)
            {
                using var r = session.Run(inputs, outputNames);
            }

            var stopwatch = Stopwatch.StartNew();
            int count = 0;
            while (stopwatch.Elapsed < TimedWindow)
            {
                using var r = session.Run(inputs, outputNames);
                count++;
            }
            stopwatch.Stop();

            if (count == 0)
                throw new InvalidOperationException("No inferences completed.");

            return stopwatch.Elapsed.TotalMilliseconds / count;
        }

        private static int[] BuildInputDimensions(int[] modelDimensions)
        {
            if (modelDimensions == null || modelDimensions.Length == 0)
                return new[] { 1, 3, DefaultImageSize, DefaultImageSize };

            var dims = (int[])modelDimensions.Clone();
            for (int i = 0; i < dims.Length; i++)
            {
                if (dims[i] >= 1) continue;

                dims[i] = i switch
                {
                    0 => 1,
                    1 => 3,
                    _ => DefaultImageSize
                };
            }
            return dims;
        }

        private static string FindBenchmarkModel()
        {
            string modelsDir = Path.Combine(AppContext.BaseDirectory, "bin", "models");
            if (!Directory.Exists(modelsDir))
                throw new FileNotFoundException($"Models folder not found: {modelsDir}");

            foreach (string preferredName in new[] { "KORVUS-V4.onnx", "KORVUS-V3.onnx" })
            {
                string preferred = Path.Combine(modelsDir, preferredName);
                if (File.Exists(preferred))
                    return preferred;
            }

            string? any = Directory.EnumerateFiles(modelsDir, "*.onnx").FirstOrDefault();
            if (any == null)
                throw new FileNotFoundException($"No .onnx model found in {modelsDir}");

            return any;
        }

        private static void WriteResult(string outputPath, string contents)
        {
            try
            {
                string? dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(outputPath, contents);
            }
            catch
            {

            }
        }
    }
}
