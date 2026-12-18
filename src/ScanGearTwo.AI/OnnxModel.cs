using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// One network, loaded from <c>Models\</c> next to the program. It runs on the graphics card with DirectML when
    /// there is one that works (Windows 10 and 11), otherwise on the processor with all its cores.
    /// </summary>
    public sealed class OnnxModel : IDisposable
    {
        /// <summary>Only errors: the notes about shape operations left on the CPU are normal with DirectML.</summary>
        private const OrtLoggingLevel Quiet = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR;

        private readonly InferenceSession _session;
        private readonly string _input;

        /// <summary>"GPU" or "CPU": where the network runs.</summary>
        public string Device { get; }

        public Action<string> Log { get; set; }

        public OnnxModel(string file, bool cpuOnly = false)
        {
            string path = Find(file);
            if (!cpuOnly)
            {
                try
                {
                    var gpu = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, LogSeverityLevel = Quiet };
                    gpu.AppendExecutionProvider_DML(0);
                    _session = new InferenceSession(path, gpu);
                    Device = "GPU";
                }
                catch (Exception e) when (e is OnnxRuntimeException || e is DllNotFoundException || e is EntryPointNotFoundException)
                {
                    _session = null;
                }
            }
            if (_session == null)
            {
                var cpu = new SessionOptions { IntraOpNumThreads = Environment.ProcessorCount, LogSeverityLevel = Quiet };
                _session = new InferenceSession(path, cpu);
                Device = "CPU";
            }
            _input = _session.InputMetadata.Keys.First();
        }

        /// <summary>The models folder: next to the program, or in the source tree when run from the build output.</summary>
        public static string Find(string file)
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var dir in new[] { Path.Combine(here, "Models"), Path.Combine(here, @"..\..\..\..\ScanGearTwo.AI\Models") })
            {
                string p = Path.GetFullPath(Path.Combine(dir, file));
                if (File.Exists(p)) return p;
            }
            throw new FileNotFoundException($"Modello {file} non trovato nella cartella Models del programma.");
        }

        /// <summary>
        /// Runs the network on one tile, (1, 3, h, w) RGB from 0 to 1, with its scalar inputs (name, value) shaped
        /// (1, 1, 1, 1). Returns the output tensor (1, 3, H, W).
        /// </summary>
        public DenseTensor<float> Run(DenseTensor<float> tile, params (string Name, float Value)[] scalars)
        {
            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_input, tile) };
            foreach (var (name, value) in scalars)
                inputs.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(new[] { value }, new[] { 1, 1, 1, 1 })));
            // The output lives in the session's memory until the results are disposed: copy it out first.
            using (var results = _session.Run(inputs))
            {
                var t = results.First().AsTensor<float>();
                return new DenseTensor<float>(t.ToArray(), t.Dimensions.ToArray());
            }
        }

        public void Dispose() => _session.Dispose();
    }
}
