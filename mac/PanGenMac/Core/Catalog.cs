namespace PanGenMac.Core;

/// Pinned downloads. Every URL names an exact revision; every file is
/// verified by exact size plus SHA-256 (LFS files) or Git blob SHA-1
/// (small files). Models are never bundled with the app.
public sealed record RemoteFile(string Path, long Bytes, string? Sha256, string? GitBlob);

public sealed record DownloadPack(string Key, string Label, string BaseUrl,
    IReadOnlyList<RemoteFile> Files, string Licence, string LicenceUrl)
{
    public long TotalBytes => Files.Sum(f => f.Bytes);
}

public static class Catalog
{
    public const string QwenLicenceUrl =
        "https://huggingface.co/ddalcu/Qwen-Image-2.1-MLX-Serve-4bit/resolve/1cdbb51e8f9269ea9f81d76b7190547f9eb3c512/LICENSE";
    public const string ApacheUrl = "https://www.apache.org/licenses/LICENSE-2.0";

    public static readonly RemoteFile EngineTarball = new(
        "mlx-serve-bin-macos-arm64.tar.gz", 98356049,
        "6af05dfbe960ebcc3a172fa1fcd4662fc9b3471bb8bd031da125eaaa748ca2fa", null);
    public const string EngineUrl =
        "https://github.com/ddalcu/mlx-serve/releases/download/v26.12.4/mlx-serve-bin-macos-arm64.tar.gz";
    public const string EngineDirName = "mlx-serve-macos-arm64";

    // The 4-bit pack card says Apache-2.0, but the pack's own LICENSE and the
    // official Qwen repository use the Qwen Research License Agreement.
    // PanGen follows the actual licence: non-commercial research/evaluation
    // only, explicit acceptance before download, never bundled.
    public static readonly DownloadPack Qwen = new(
        "qwen", "Qwen-Image 2.1 (MLX 4-bit)",
        "https://huggingface.co/ddalcu/Qwen-Image-2.1-MLX-Serve-4bit/resolve/1cdbb51e8f9269ea9f81d76b7190547f9eb3c512/",
        new RemoteFile[]
        {
        new(".gitattributes", 1580, null, "b2ef89be59c5792bf037a43d1bb69d922d28e9d8"),
        new("LICENSE", 7831, null, "13ae08d5a5828f508cf0e852b1b316c0c0bbb9b3"),
        new("README.md", 2035, null, "bc0b2bc87503f65d72c648da8bb637568a0214eb"),
        new("config.json", 117, null, "623ef1e3fa7bd18ff495f114c4357d142c7ff1ed"),
        new("model_index.json", 447, null, "85d02d05f150cbe24a8fd3542062b565767bbe7b"),
        new("processor/tokenizer.json", 11422654, "aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4", "cd71f61a15a522601badb3dc960d800d9cb3766c"),
        new("processor/tokenizer_config.json", 5445, null, "fec7f182135c384a08ea2fc9635566ca79c45afc"),
        new("scheduler/scheduler_config.json", 485, null, "45cd05b021892b1cafbd16d61ce692637e88bedd"),
        new("text_encoder/config.json", 1517, null, "581ce4655dde5272e577065dd08b1fda7e97d6e8"),
        new("text_encoder/model-00001-of-00004.safetensors", 2499907377, "a34e4d4da153672997d985e0f481055f3c4f4e9bbddad412c93ff446be63c064", "e7df57ac4185d7d3529c06dd4a49132c285e12a9"),
        new("text_encoder/model-00002-of-00004.safetensors", 1382808291, "eb7dbd0345c3c33ba397f65b789e40b73c82f19fefd226ba17b54a0b48eaea74", "b5ac5c7baed9c0a212e9a1d1e83c2c8dd7cc56b7"),
        new("text_encoder/model-00003-of-00004.safetensors", 1382808327, "a9cdc253f7b6cc676256de82ba6204c534a0017b008b818f925273cd787316b0", "eb7ee6f6fc54105b8d40d069545f1aafbd962ba7"),
        new("text_encoder/model-00004-of-00004.safetensors", 410603847, "98b02a3ef8de4da20df504bf8804854e601797bf8c0a56a7730baf84b07d165e", "8f3b5ac8ea990a3b6df5894e191dce4982490d1e"),
        new("transformer/config.json", 370, null, "706df60672976086089e99f6595037f917d7602e"),
        new("transformer/diffusion_pytorch_model-00001-of-00002.safetensors", 2974367042, "0ccdbb08066e2a30ba0b98567b94d1e920af19ab0cf829f36e801befaf0ee15f", "bf0a0a411f8c153d0a183bbb88f7dd71382ddefa"),
        new("transformer/diffusion_pytorch_model-00002-of-00002.safetensors", 1223193789, "0b1f03fca0e8178d628adc444112291015af7ddf6c64e62ccd76e471aee31875", "c89104bec1a041de381fa7cbe7fe1c6a1a5ce2cc"),
        new("vae/config.json", 2079, null, "ac6fe795d898a5eff16e4527256c2d039f5b0d4b"),
        new("vae/diffusion_pytorch_model.safetensors", 1323975004, "63ad547a30bd9cd520ced933b747bacdbbed8e37ea7eb1ab3b47921644dc47b4", "c2fc6c0215f399e714ab1c37d40f27f959c0ae01"),
        },
        "Qwen Research License (non-commercial use only)", QwenLicenceUrl);

    public static readonly RemoteFile Ausboss = new(
        "qwen-image-2.1-outpaint-v2.safetensors", 159436576,
        "3611a5ccae5f790405eeacf1dfb2c89285c1e4f2987b9abc88cd0161a60eca28", null);
    public const string AusbossUrl =
        "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/dca5bdc7eb328f6021f330140f64b00a820ae5cd/qwen-image-2.1-outpaint-v2.safetensors";

    // Apache-2.0. The Runpod pack has no separate licence file; PanGen links
    // the licence rather than claiming the pack contains one.
    public static readonly DownloadPack Klein = new(
        "klein", "FLUX.2 Klein 4B (MLX 4-bit)",
        "https://huggingface.co/Runpod/FLUX.2-klein-4B-mflux-4bit/resolve/7ee1b3aa8178a1240050490072196a57da2bf2a9/",
        new RemoteFile[]
        {
        new(".gitattributes", 1580, null, "f1ca65ce6a5b0774360fde1ec05157d9f937aaa2"),
        new("README.md", 2836, null, "7d1e1fc6ab08203f27f685fad59a5ef1c7e545c3"),
        new("config.json", 455, null, "fd8bd8ad4993a69c6c22bf8bb528b243af2759e6"),
        new("text_encoder/0.safetensors", 2135435091, "4425bbe79bdf4d171dfa16117d61a174a22bdfab971478bd9eb7962eea855212", "26d23b45f54460407bd64a64854e36e4d7c085a9"),
        new("text_encoder/1.safetensors", 127582109, "941c6099f3014d6e4eb6af7deba890e1423b41e0fe4a9a218afb6b17d61c8bc8", "ad8fe29820ce7c5f82688df5f067c70b00e7f8cf"),
        new("text_encoder/model.safetensors.index.json", 51332, null, "778b3419ca29f5295acf46d65540f1564379847f"),
        new("tokenizer/chat_template.jinja", 4168, null, "01be9b307daa2d425f7c168c9fb145a286e0afb4"),
        new("tokenizer/tokenizer.json", 11422650, "be75606093db2094d7cd20f3c2f385c212750648bd6ea4fb2bf507a6a4c55506", "c7afbed2efcdf019f88ab0572ec29d3bf595dfe2"),
        new("tokenizer/tokenizer_config.json", 348, null, "be8885e0c6b33e03bf589fdef5eaab60c7f35e1b"),
        new("transformer/0.safetensors", 2145323701, "b8b21514b059d129cf27ea0650ede92608ae05b8c99ab7239148c69da954f82b", "3a812471e7e646da42c1f3613918a147645ee8c4"),
        new("transformer/1.safetensors", 34727730, "a85ce666eaa791dd7d8082352a61a9f3e24b36e04604bbe3856e7bebd5d61589", "ec1c5392bcfafb2e3294a6f0967a8251393668a6"),
        new("transformer/model.safetensors.index.json", 26908, null, "6a5239e9c40951e75ae9ce1383d725639b9e9708"),
        new("vae/0.safetensors", 165107912, "5053e0f1a87db7b97dc9f43ddba152c0d77858e87ab515fdf2ed9e6ca0374fab", "ed158f61323b7e8ef5169bf5e8849240a3e4afa6"),
        new("vae/model.safetensors.index.json", 17547, null, "36fe72fc73ddc28db3c427297272c984597cdae7"),
        },
        "Apache-2.0", ApacheUrl);

    public static string Human(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.00} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.0} MB",
        >= 1_000 => $"{bytes / 1e3:0.0} KB",
        _ => $"{bytes} bytes",
    };
}
