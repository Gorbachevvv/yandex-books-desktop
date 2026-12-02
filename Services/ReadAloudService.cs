using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace YandexBooksDesktop.Services;

/// <summary>Reads text with the system speech voices (a Russian one when installed).</summary>
public sealed class ReadAloudService : IDisposable
{
    private readonly SpeechSynthesizer _synthesizer = new();
    private readonly MediaPlayer _player = new();
    private int _generation;

    public ReadAloudService()
    {
        var voice = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
        if (voice is not null)
        {
            _synthesizer.Voice = voice;
        }

        HasRussianVoice = voice is not null;
        _player.MediaEnded += (_, _) =>
        {
            if (IsSpeaking)
            {
                IsSpeaking = false;
                // Raised on a background thread.
                ChunkFinished?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public event EventHandler? ChunkFinished;

    public bool IsSpeaking { get; private set; }

    public bool HasRussianVoice { get; }

    public async Task SpeakAsync(string text)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var generation = ++_generation;
        var stream = await _synthesizer.SynthesizeTextToStreamAsync(text);
        if (generation != _generation)
        {
            // Stopped or restarted while synthesizing.
            stream.Dispose();
            return;
        }

        _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
        IsSpeaking = true;
        _player.Play();
    }

    public void Stop()
    {
        _generation++;
        IsSpeaking = false;
        _player.Pause();
        _player.Source = null;
    }

    public void Dispose()
    {
        Stop();
        _player.Dispose();
        _synthesizer.Dispose();
    }
}
