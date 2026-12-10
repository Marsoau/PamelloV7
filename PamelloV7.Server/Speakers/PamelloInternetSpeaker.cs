using System.Net;
using PamelloV7.Audio.Modules;
using PamelloV7.Framework.Audio.Attributes;
using PamelloV7.Framework.Audio.Modules.Base;
using PamelloV7.Framework.Audio.Points;
using PamelloV7.Framework.Audio.Services;
using PamelloV7.Framework.Config;
using PamelloV7.Framework.Entities;
using PamelloV7.Framework.Entities.Base;
using PamelloV7.Framework.Entities.Other;
using PamelloV7.Framework.Logging;

namespace PamelloV7.Server.Speakers;

[DependsOnModule<AudioBuffer>("Buffer", "A local buffer")]
[DependsOnModule<AudioSilence>("Silence", "To use when there is no audio in the buffer")]
[DependsOnModule<AudioChoice>("Choice", "To choose between buffer and silence")]
[DependsOnModule<AudioPump>("Pump", "To pump audio from choice to converter")]
[DependsOnModule<FFmpegMp3Converter>("Converter", "To convert PCM audio to mp3")]
[DependsOnModule<AudioCopy>("Copy", "To copy audio to all connected listeners")]
public class PamelloInternetSpeaker : PamelloDynamicEntity, IPamelloInternetSpeaker, IAudioDependant
{
    private readonly IPamelloAudioSystem _audio;
    
    private string _name;
    
    public override string Name => _name;
    public override bool IsDeleted { get; set; }

    public override string SetName(string name, IPamelloUser scopeUser) {
        return _name = name;
    }

    public AudioBuffer Buffer { get; }
    public AudioSilence Silence { get; }
    public AudioChoice Choice { get; }
    public AudioPump Pump { get; }
    public FFmpegMp3Converter Converter { get; }
    public AudioCopy Copy { get; }
    
    public IPamelloPlayer Player { get; }

    private readonly List<PamelloInternetSpeakerListener> _listeners = [];
    public IEnumerable<IPamelloListener> Listeners => _listeners;
    IAudioModuleWithInput IPamelloSpeaker.InputModule => Buffer;
    
    public bool IsAvailableFor(IPamelloUser user) => true;
    
    public string GetUrl() {
        return $"{(ServerConfig.Root.HostName.Split(":").FirstOrDefault() == "localhost" || IPAddress.TryParse(ServerConfig.Root.HostName.Split(":").FirstOrDefault(), out _)
            ? "http"
            : "https"
        )}://{ServerConfig.Root.HostName}/Audio/Out/{Name}";
    }

    public PamelloInternetSpeaker(int id, string name, IPamelloPlayer player, IServiceProvider services) : base(id, services) {
        Player = player;
        
        _name = name;

        _audio = services.GetRequiredService<IPamelloAudioSystem>();
        
        Buffer = _audio.RegisterModule(new AudioBuffer(3840 * 5));
        Silence = _audio.RegisterModule(new AudioSilence());
        Choice = _audio.RegisterModule(new AudioChoice());
        Pump = _audio.RegisterModule(new AudioPump(3840));
        Converter = _audio.RegisterModule(new FFmpegMp3Converter());
        Copy = _audio.RegisterModule(new AudioCopy());
    }

    public void InitDependant() {
        Buffer.Output.ConnectedPoint = Choice.AddInput();
        Silence.Output.ConnectedPoint = Choice.AddInput();
        
        Pump.Input.ConnectedPoint = Choice.Output;
        Pump.Output.ConnectedPoint = Converter.Input;
        
        Converter.Output.ConnectedPoint = Copy.Input;
        
        Pump.Interval = TimeSpan.FromMilliseconds(20);
        Pump.Start();
        
        Player.AddSpeaker(this);
    }
    
    public async Task<IPamelloListener> CreateListener(HttpResponse response, CancellationToken ct, IPamelloUser? user) {
        var listener = _audio.RegisterDependant(new PamelloInternetSpeakerListener(response, ct, this, user, _services));
        
        try {
            listener.CopyOutput = Copy.AddOutput();
            listener.Sink.Input.ConnectedPoint = listener.CopyOutput;
            
            lock (_listeners) _listeners.Add(listener);
            
            await listener.Sink.InitializeConnection();
            
            return listener;
        }
        catch {
            DeleteListener(listener);
            throw;
        }
    }
    
    public bool DeleteListener(PamelloInternetSpeakerListener listener) {
        if (listener.CopyOutput is not null) Copy.RemoveOutput(listener.CopyOutput);
        
        lock (_listeners) _listeners.Remove(listener);
        
        _audio.DeleteDependant(listener);
        
        return true;
    }

    public void DeleteDependant() {
        Pump.Stop().Wait();
    }
}
