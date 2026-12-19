using Microsoft.ML.OnnxRuntime;
using System.IO;

namespace Korvus.AILogic
{

    internal static class OnnxModelSessionFactory
    {

        public static AIEngine BuildEngine =>
#if ENGINE_TENSORRT
            AIEngine.TensorRT;
#else
            AIEngine.DirectML;
#endif

        public static string BuildEngineDisplayName => EngineDisplayName(BuildEngine);

        public static string EngineDisplayName(AIEngine engine) => engine switch
        {
            AIEngine.TensorRT => "TensorRT",
            _ => "ONNX Runtime + DirectML"
        };

        private static SessionOptions CreateDefaultOptions(bool useAccelerator)
        {
            int processorCount = Environment.ProcessorCount;

            bool acceleratedGraph = useAccelerator && BuildEngine != AIEngine.DirectML;

            var sessionOptions = new SessionOptions
            {
                EnableCpuMemArena = true,
                EnableMemoryPattern = true,
                GraphOptimizationLevel = acceleratedGraph
                    ? GraphOptimizationLevel.ORT_DISABLE_ALL
                    : GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                InterOpNumThreads = 1,
                IntraOpNumThreads = acceleratedGraph ? 1 : Math.Max(1, processorCount - 1)
            };

            sessionOptions.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            sessionOptions.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");

            return sessionOptions;
        }

        internal static OnnxModelLoadResult Load(string modelPath, bool useAccelerator)
        {
            using SessionOptions sessionOptions = CreateDefaultOptions(useAccelerator);

            if (useAccelerator)
                AppendAcceleratedProvider(sessionOptions);

            sessionOptions.AppendExecutionProvider_CPU();

            InferenceSession? session = null;
            FileStream? lockStream = null;
            try
            {
                lockStream = new FileStream(modelPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] modelBytes = new byte[lockStream.Length];
                lockStream.ReadExactly(modelBytes);

                session = new InferenceSession(modelBytes, sessionOptions);
                var result = new OnnxModelLoadResult(session, new List<string>(session.OutputMetadata.Keys), lockStream);
                session = null;
                lockStream = null;
                return result;
            }
            catch
            {
                lockStream?.Dispose();
                throw;
            }
            finally
            {
                session?.Dispose();
            }
        }

        private static void AppendAcceleratedProvider(SessionOptions options)
        {
#if ENGINE_TENSORRT
            options.AppendExecutionProvider_Tensorrt(0);
            options.AppendExecutionProvider_CUDA(0);
#else
            options.AppendExecutionProvider_DML();
#endif
        }
    }

    internal sealed record OnnxModelLoadResult(
        InferenceSession Session,
        List<string> OutputNames,
        FileStream? ModelLockStream) : IDisposable
    {
        public void Dispose()
        {
            Session.Dispose();
            ModelLockStream?.Dispose();
        }
    }
}
