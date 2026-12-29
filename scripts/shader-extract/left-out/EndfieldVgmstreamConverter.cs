using System;

namespace AnimeStudio.Endfield
{
    /// <summary>Written for Gamey: stands in for AnimeStudio's audio export, which needs a FLAC encoder. Gamey only reads shaders.</summary>
    public sealed class EndfieldVgmstreamConverter
    {
        public static EndfieldVgmstreamConverter CreateDefault() => throw new NotSupportedException("This build of AnimeStudio only exports shaders.");
        public void ConvertBytes(byte[] wemData, string outputPath) => throw new NotSupportedException();
        public void ConvertBytesToFlac(byte[] wemData, string outputPath) => throw new NotSupportedException();
    }
}
