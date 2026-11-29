// Pure PCM checks: no decoder, network, playback device or running application.
int count=0;
ReceptionProfileChecks.Run((name,check)=>{check();count++;Console.WriteLine("PASS "+name);});
Console.WriteLine($"PASS {count} reception profile scenarios (synthetic PCM, no audio device)");
