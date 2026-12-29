namespace AnimeStudio
{
    /// <summary>Written for Gamey: stands in for AnimeStudio's audio export, which needs FMOD. Gamey only reads shaders.</summary>
    public class AudioClipConverter
    {
        public AudioClipConverter(AudioClip audioClip) { }
        public bool IsSupport => false;
        public byte[] ConvertToWav() => null;
        public string GetExtensionName() => ".AudioClip";
    }
}
