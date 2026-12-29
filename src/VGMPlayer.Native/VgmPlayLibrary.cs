using System.Runtime.InteropServices;

namespace VGMPlayer.Native;

public sealed unsafe class VgmPlayLibrary
{
    private static readonly object Sync = new();
    private static VgmPlayLibrary? _instance;

    public IntPtr Handle { get; }
    internal VgmPlayerApiV1* Api { get; }
    internal VgmPlayerPcmApiV1* PcmApi { get; }
    internal VgmPlayerPeakApiV1* PeakApi { get; }
    internal VgmPlayerSongApiV1* SongApi { get; }
    public string LoadedPath { get; }

    private VgmPlayLibrary(
        IntPtr handle,
        VgmPlayerApiV1* api,
        VgmPlayerPcmApiV1* pcmApi,
        VgmPlayerPeakApiV1* peakApi,
        VgmPlayerSongApiV1* songApi,
        string loadedPath)
    {
        Handle = handle;
        Api = api;
        PcmApi = pcmApi;
        PeakApi = peakApi;
        SongApi = songApi;
        LoadedPath = loadedPath;
    }

    public static VgmPlayLibrary Load(string? dllPath = null)
    {
        lock (Sync)
        {
            if (_instance is not null)
                return _instance;

            string candidate = dllPath ?? ResolveDefaultPath();
            IntPtr handle = NativeLibrary.Load(candidate);
            try
            {
                IntPtr exportPtr = NativeLibrary.GetExport(handle, "vgm_get_player_api");
                var getApi = (delegate* unmanaged[Cdecl]<uint, uint, VgmPlayerApiV1*>)exportPtr;
                VgmPlayerApiV1* api = getApi(VgmConstants.PlayerMajor, VgmConstants.PlayerMinor);
                if (api == null)
                    throw new InvalidOperationException(
                        $"vgm_get_player_api({VgmConstants.PlayerMajor}, {VgmConstants.PlayerMinor}) returned null.");

                if (api->Major != VgmConstants.PlayerMajor ||
                    api->Minor != VgmConstants.PlayerMinor ||
                    api->StructSize < (uint)sizeof(VgmPlayerApiV1))
                {
                    throw new InvalidOperationException(
                        $"Incompatible vgmplay.dll ABI: got {api->Major}.{api->Minor} (size {api->StructSize}), expected {VgmConstants.PlayerMajor}.{VgmConstants.PlayerMinor} (size >= {sizeof(VgmPlayerApiV1)}).");
                }

                VgmPlayerPcmApiV1* pcmApi = api->Pcm(VgmConstants.PcmApiMajor, VgmConstants.PcmApiMinor);
                if (pcmApi == null ||
                    pcmApi->Major != VgmConstants.PcmApiMajor ||
                    pcmApi->Minor != VgmConstants.PcmApiMinor ||
                    pcmApi->StructSize < (uint)sizeof(VgmPlayerPcmApiV1))
                {
                    throw new InvalidOperationException(
                        $"Incompatible vgmplay.dll PCM API: expected {VgmConstants.PcmApiMajor}.{VgmConstants.PcmApiMinor} (size >= {sizeof(VgmPlayerPcmApiV1)}).");
                }

                VgmPlayerPeakApiV1* peakApi = api->Peaks(VgmConstants.PeakApiMajor, VgmConstants.PeakApiMinor);
                if (peakApi == null ||
                    peakApi->Major != VgmConstants.PeakApiMajor ||
                    peakApi->Minor != VgmConstants.PeakApiMinor ||
                    peakApi->StructSize < (uint)sizeof(VgmPlayerPeakApiV1))
                {
                    throw new InvalidOperationException(
                        $"Incompatible vgmplay.dll Peak API: expected {VgmConstants.PeakApiMajor}.{VgmConstants.PeakApiMinor} (size >= {sizeof(VgmPlayerPeakApiV1)}).");
                }

                VgmPlayerSongApiV1* songApi = api->Songs(VgmConstants.SongApiMajor, VgmConstants.SongApiMinor);
                if (songApi == null ||
                    songApi->Major != VgmConstants.SongApiMajor ||
                    songApi->Minor != VgmConstants.SongApiMinor ||
                    songApi->StructSize < (uint)sizeof(VgmPlayerSongApiV1))
                {
                    throw new InvalidOperationException(
                        $"Incompatible vgmplay.dll Song API: expected {VgmConstants.SongApiMajor}.{VgmConstants.SongApiMinor} (size >= {sizeof(VgmPlayerSongApiV1)}).");
                }

                _instance = new VgmPlayLibrary(handle, api, pcmApi, peakApi, songApi, candidate);
                return _instance;
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }
    }

    private static string ResolveDefaultPath()
    {
        string baseCandidate = Path.Combine(AppContext.BaseDirectory, "vgmplay.dll");
        if (File.Exists(baseCandidate))
            return baseCandidate;

        return "vgmplay.dll";
    }
}
