using System.IO;
using System.Text;

namespace Korvus.Other
{
    /// <summary>
    /// Lê apenas as linhas novas de um log que só cresce. Percebe quando o arquivo foi trocado
    /// (jogo reaberto) comparando os últimos bytes já lidos, e então recomeça do início.
    /// </summary>
    internal sealed class IncrementalLogReader
    {
        private const int ChunkBytes = 1024 * 1024;
        private const int MaxLineBufferBytes = 16 * 1024 * 1024;
        private const int AnchorBytes = 64;

        private long _offset;
        private byte[] _anchor = Array.Empty<byte>();

        public void Reset()
        {
            _offset = 0;
            _anchor = Array.Empty<byte>();
        }

        /// <summary>
        /// Entrega cada linha completa nova e retorna o trecho final ainda sem quebra de linha
        /// (vazio se não houver). Esse trecho será entregue de novo quando a linha terminar.
        /// </summary>
        public string Read(string path, Action onRestart, Action<string> onLine)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = fs.Length;

            if (!IsSameLog(fs, length))
            {
                Reset();
                onRestart();
            }

            byte[] buffer = new byte[(int)Math.Clamp(length - _offset, 1, ChunkBytes)];
            while (_offset < length)
            {
                int wanted = (int)Math.Min(buffer.Length, length - _offset);
                fs.Seek(_offset, SeekOrigin.Begin);
                int read = fs.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
                if (read == 0)
                    break;

                int lineBytes = buffer.AsSpan(0, read).LastIndexOf((byte)'\n') + 1;
                if (lineBytes == 0)
                {
                    if (read == buffer.Length && _offset + read < length && buffer.Length < MaxLineBufferBytes)
                    {
                        Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaxLineBufferBytes));
                        continue;
                    }

                    return Encoding.UTF8.GetString(buffer, 0, read).TrimEnd('\r');
                }

                using (var reader = new StringReader(Encoding.UTF8.GetString(buffer, 0, lineBytes)))
                {
                    while (reader.ReadLine() is { } line)
                        onLine(line);
                }

                _offset += lineBytes;
                UpdateAnchor(buffer.AsSpan(0, lineBytes));
            }

            return string.Empty;
        }

        private void UpdateAnchor(ReadOnlySpan<byte> newlyRead)
        {
            if (newlyRead.Length >= AnchorBytes)
            {
                _anchor = newlyRead.Slice(newlyRead.Length - AnchorBytes, AnchorBytes).ToArray();
                return;
            }

            int keepOld = Math.Min(_anchor.Length, AnchorBytes - newlyRead.Length);
            byte[] combined = new byte[keepOld + newlyRead.Length];
            if (keepOld > 0)
                _anchor.AsSpan(_anchor.Length - keepOld, keepOld).CopyTo(combined);
            newlyRead.CopyTo(combined.AsSpan(keepOld));
            _anchor = combined;
        }

        private bool IsSameLog(FileStream fs, long length)
        {
            if (length < _offset)
                return false;
            if (_anchor.Length == 0)
                return true;

            byte[] current = new byte[_anchor.Length];
            fs.Seek(_offset - _anchor.Length, SeekOrigin.Begin);
            int read = fs.ReadAtLeast(current, current.Length, throwOnEndOfStream: false);
            return read == current.Length && current.AsSpan().SequenceEqual(_anchor);
        }
    }
}
