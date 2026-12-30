using MultiMic.Core;

namespace MultiMic.Core.Tests;

public class SourceSelectorTests
{
    private readonly SourceSelector _selector = new();
    private MicState _headset = new("headset", 0, true, false, 0);
    private MicState _table = new("table", 1, true, false, 0);

    private int Run(double ms)
    {
        int switches = 0;
        for (double t = 0; t < ms; t += 10)
        {
            string? before = _selector.ActiveId;
            _selector.Update([_headset, _table], 10);
            if (_selector.ActiveId != before) switches++;
        }
        return switches;
    }

    private void Speak(ref MicState mic, float snr = 30) => mic = mic with { IsVoice = true, SnrDb = snr };
    private void Quiet(ref MicState mic) => mic = mic with { IsVoice = false, SnrDb = 0 };

    [Fact]
    public void Starts_on_table_mic_when_nobody_speaks()
    {
        Run(100);
        Assert.Equal("table", _selector.ActiveId);
    }

    [Fact]
    public void Switches_fast_when_current_mic_hears_nothing()
    {
        Run(1000);
        Speak(ref _headset);
        Run(50);
        Assert.Equal("headset", _selector.ActiveId);
    }

    [Fact]
    public void Preferred_mic_takes_over_only_after_hold_time()
    {
        Speak(ref _table);
        Run(1000);
        Speak(ref _headset);
        Run(250);
        Assert.Equal("table", _selector.ActiveId);
        Run(100);
        Assert.Equal("headset", _selector.ActiveId);
    }

    [Fact]
    public void Slightly_louder_table_mic_does_not_beat_priority()
    {
        Speak(ref _headset, 30);
        Run(1000);
        Speak(ref _table, 35);
        Assert.Equal(0, Run(3000));
        Assert.Equal("headset", _selector.ActiveId);
    }

    [Fact]
    public void Clearly_better_table_mic_beats_a_headset_lying_on_the_desk()
    {
        Speak(ref _headset, 12);
        Run(1000);
        Speak(ref _table, 35);
        Run(1000);
        Assert.Equal("table", _selector.ActiveId);
    }

    [Fact]
    public void Short_speech_pauses_do_not_switch()
    {
        Speak(ref _headset);
        Speak(ref _table, 25);
        Run(1000);
        int switches = 0;
        for (int i = 0; i < 20; i++)
        {
            // The table mic keeps hearing a little longer (room echo).
            Quiet(ref _headset); switches += Run(150);
            Quiet(ref _table); switches += Run(100);
            Speak(ref _headset); Speak(ref _table, 25); switches += Run(300);
        }
        Assert.Equal(0, switches);
        Assert.Equal("headset", _selector.ActiveId);
    }

    [Fact]
    public void Missed_syllables_on_the_current_mic_do_not_switch()
    {
        Speak(ref _headset);
        Speak(ref _table, 32);
        Run(1000);
        int switches = 0;
        for (int i = 0; i < 10; i++)
        {
            // Still loud on the headset, but the voice detector says no for 600 ms.
            _headset = _headset with { IsVoice = false, SnrDb = 25 }; switches += Run(600);
            Speak(ref _headset); switches += Run(400);
        }
        Assert.Equal(0, switches);
    }

    [Fact]
    public void A_headset_unplugged_mid_sentence_is_left_quickly_and_no_word_is_lost()
    {
        Speak(ref _headset, 60);
        Speak(ref _table, 14); // a noisy room
        Run(1000);
        Assert.Equal("headset", _selector.ActiveId);
        _headset = _headset with { IsVoice = false, SnrDb = 1 };
        Run(260);
        Assert.Equal("table", _selector.ActiveId);
        Assert.InRange(_selector.MissedMs, 200, 330);
    }

    [Fact]
    public void Boom_flipped_up_mid_sentence_moves_to_table_after_hold()
    {
        Speak(ref _headset);
        Speak(ref _table, 20);
        Run(1000);
        Quiet(ref _headset);
        Run(400);
        Assert.Equal("table", _selector.ActiveId);
    }

    [Fact]
    public void Unplugged_mic_is_left_immediately()
    {
        Speak(ref _headset);
        Run(1000);
        _headset = _headset with { Usable = false };
        Run(10);
        Assert.Equal("table", _selector.ActiveId);
    }

    [Fact]
    public void Removed_device_is_left_immediately_and_no_mics_gives_null()
    {
        Speak(ref _headset);
        Run(1000);
        Assert.Equal("table", _selector.Update([_table], 10));
        Assert.Null(_selector.Update([], 10));
    }

    [Fact]
    public void Forced_mic_is_used_until_it_becomes_unusable()
    {
        _selector.ForcedId = "table";
        Speak(ref _headset, 40);
        Run(1000);
        Assert.Equal("table", _selector.ActiveId);
        _table = _table with { Usable = false };
        Run(10);
        Assert.Equal("headset", _selector.ActiveId);
    }

    [Fact]
    public void Noise_without_voice_never_wins()
    {
        Run(100);
        _headset = _headset with { IsVoice = false, SnrDb = 40 };
        Assert.Equal(0, Run(5000));
        Assert.Equal("table", _selector.ActiveId);
    }
}

public class HeadsetAndTableTests
{
    private readonly SourceSelector _s = new();
    private void Run(double ms, bool headsetVoice, float headsetSnr, bool tableVoice, float tableSnr)
    {
        for (double t = 0; t < ms; t += 10)
            _s.Update([new("headset", 0, true, headsetVoice, headsetSnr), new("table", 1, true, tableVoice, tableSnr)], 10);
    }

    [Fact]
    public void Short_noises_near_the_table_mic_do_not_take_over_from_a_silent_headset()
    {
        Run(1000, true, 40, true, 25);
        Assert.Equal("headset", _s.ActiveId);
        for (int i = 0; i < 20; i++)
        {
            Run(1000, false, 3, false, 0);
            Run(100, false, 3, true, 19); // a key press or click
            Assert.Equal("headset", _s.ActiveId);
        }
        Run(1000, false, 3, false, 0);
        for (int i = 0; i < 4; i++) { Run(40, false, 3, true, 20); Run(50, false, 3, false, 5); } // rattling
        Assert.Equal("headset", _s.ActiveId);
        Run(1000, false, 3, false, 0);
        Run(1000, false, 3, true, 9); // faint murmur
        Assert.Equal("headset", _s.ActiveId);
    }

    [Fact]
    public void Real_speech_at_the_table_still_takes_over_when_the_headset_hears_nothing()
    {
        Run(1000, true, 40, true, 25);
        Run(1000, false, 2, false, 0);
        Run(250, false, 2, true, 25);
        Assert.Equal("table", _s.ActiveId);
    }
}

public class WornMicTests
{
    private readonly SourceSelector _s = new() { WornId = "buds" };
    private void Run(double ms, float buds, float table)
    {
        for (double t = 0; t < ms; t += 10)
            _s.Update([new("jack", 0, true, false, 0), new("buds", 1, true, buds > 10, buds), new("table", 2, true, table > 10, table)], 10);
    }

    [Fact]
    public void Worn_mic_is_used_from_the_start_and_while_nobody_speaks()
    {
        Run(100, 0, 0);
        Assert.Equal("buds", _s.ActiveId);
    }

    [Fact]
    public void Returns_to_the_worn_mic_after_a_pause_on_the_table_mic()
    {
        Run(500, 0, 0);
        Run(500, 0, 30);
        Assert.Equal("table", _s.ActiveId);
        Run(2000, 0, 0);
        Assert.Equal("table", _s.ActiveId);
        Run(1500, 0, 0);
        Assert.Equal("buds", _s.ActiveId);
    }

    [Fact]
    public void A_worn_mic_that_hears_nothing_is_not_returned_to_until_it_works()
    {
        Run(500, 0, 0);
        Run(2000, 0, 30); // the user speaks, only the table mic hears it
        Assert.True(_s.WornIsDeaf);
        for (int i = 0; i < 5; i++)
        {
            Run(6000, 0, 0);
            Assert.Equal("table", _s.ActiveId); // so the next sentence is not cut
            Run(1000, 0, 30);
        }
        Run(1000, 35, 25); // plugged in again
        Assert.False(_s.WornIsDeaf);
        Assert.Equal("buds", _s.ActiveId);
    }

    [Fact]
    public void Both_hearing_the_user_the_worn_mic_wins()
    {
        Run(500, 0, 30);
        Run(1000, 35, 25);
        Assert.Equal("buds", _s.ActiveId);
    }

    [Theory]
    [InlineData("Headset (realme Buds Wireless 5 ANC)", "Headphones (realme Buds Wireless 5 ANC)", true)]
    [InlineData("Headset (HD 350BT Hands-Free)", "Headphones (HD 350BT)", true)]
    [InlineData("Microphone (2- Realtek USB Audio)", "Headphones (Realtek USB Audio)", true)]
    [InlineData("Microphone (KREO KAST)", "Headphones (Realtek USB Audio)", false)]
    [InlineData("Microphone", "Headphones", false)]
    public void Mic_and_output_of_one_device_are_matched(string mic, string output, bool same) => Assert.Equal(same, MicPolicy.SameDevice(mic, output));
}
