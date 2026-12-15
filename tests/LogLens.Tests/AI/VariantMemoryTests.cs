using LogLens.AI.Foundry;

namespace LogLens.Tests.AI;

/// <summary>Each test gets its own folder under the temp directory, never the real %LOCALAPPDATA%\LogLens.</summary>
public sealed class VariantMemoryTests : IDisposable
{
    private const string Gpu = "Phi-4-mini-instruct-generic-gpu:5";
    private const string Cpu = "Phi-4-mini-instruct-generic-cpu:5";
    private const string OpenVino = "phi-4-mini-instruct-openvino-gpu:2";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "loglens-tests", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "LogLens", "foundry.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Nothing_is_remembered_before_the_first_save()
    {
        var remembered = new VariantMemory(FilePath).Load();

        Assert.Null(remembered.LastWorkingId);
        Assert.Empty(remembered.CrashedIds);
    }

    [Fact]
    public void A_working_variant_is_loaded_back_and_the_folder_is_created()
    {
        Assert.True(new VariantMemory(FilePath).SaveWorking(Gpu));

        Assert.Equal(Gpu, new VariantMemory(FilePath).Load().LastWorkingId);
        Assert.Contains($"\"lastWorking\": \"{Gpu}\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void A_new_working_variant_replaces_the_old_one()
    {
        var memory = new VariantMemory(FilePath);
        memory.SaveWorking(Gpu);

        memory.SaveWorking(Cpu);

        Assert.Equal(Cpu, memory.Load().LastWorkingId);
    }

    [Fact]
    public void Crashes_are_collected_once_each_and_keep_the_working_variant()
    {
        var memory = new VariantMemory(FilePath);
        memory.SaveWorking(Cpu);

        memory.SaveCrashed(Gpu);
        memory.SaveCrashed(OpenVino);
        memory.SaveCrashed(Gpu.ToUpperInvariant());

        var remembered = memory.Load();
        Assert.Equal(Cpu, remembered.LastWorkingId);
        Assert.Equal([Gpu, OpenVino], remembered.CrashedIds);
    }

    [Fact]
    public void A_crash_of_the_working_variant_forgets_it_as_working()
    {
        var memory = new VariantMemory(FilePath);
        memory.SaveWorking(Gpu);

        memory.SaveCrashed(Gpu);

        var remembered = memory.Load();
        Assert.Null(remembered.LastWorkingId);
        Assert.Equal([Gpu], remembered.CrashedIds);
    }

    [Fact]
    public void A_crashed_variant_that_works_again_is_no_longer_crashed()
    {
        var memory = new VariantMemory(FilePath);
        memory.SaveCrashed(Gpu);
        memory.SaveCrashed(OpenVino);

        memory.SaveWorking(Gpu.ToLowerInvariant());

        var remembered = memory.Load();
        Assert.Equal(Gpu.ToLowerInvariant(), remembered.LastWorkingId);
        Assert.Equal([OpenVino], remembered.CrashedIds);
    }

    [Fact]
    public void Forgetting_the_working_variant_keeps_the_crashes_and_works_when_nothing_was_saved()
    {
        var memory = new VariantMemory(FilePath);
        Assert.True(memory.ForgetWorking());

        memory.SaveWorking(Cpu);
        memory.SaveCrashed(Gpu);
        Assert.True(memory.ForgetWorking());

        var remembered = memory.Load();
        Assert.Null(remembered.LastWorkingId);
        Assert.Equal([Gpu], remembered.CrashedIds);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{ \"lastWorking\": \"   \", \"crashed\": [\" \", null] }")]
    [InlineData("{ \"crashed\": \"not a list\" }")]
    [InlineData("[1, 2]")]
    public void A_broken_file_reads_as_nothing_remembered(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);

        var remembered = new VariantMemory(FilePath).Load();

        Assert.Null(remembered.LastWorkingId);
        Assert.Empty(remembered.CrashedIds);
    }

    [Fact]
    public void A_save_that_cannot_be_written_returns_false()
    {
        // A file where the folder should be: the folder cannot be created.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "LogLens"), "in the way");

        Assert.False(new VariantMemory(FilePath).SaveWorking(Gpu));
        Assert.False(new VariantMemory(FilePath).SaveCrashed(Gpu));
    }

    [Fact]
    public void An_empty_variant_id_is_a_programming_error()
    {
        Assert.Throws<ArgumentException>(() => new VariantMemory(FilePath).SaveWorking(" "));
        Assert.Throws<ArgumentException>(() => new VariantMemory(FilePath).SaveCrashed(""));
    }

    [Fact]
    public void The_default_file_is_in_local_app_data() =>
        Assert.EndsWith(Path.Combine("LogLens", "foundry.json"), VariantMemory.DefaultPath, StringComparison.Ordinal);
}
