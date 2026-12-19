using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public class VanillaActionTests
{
    [Fact]
    public void ColossalPulsesStayInsideCooldownAndYieldToImpact()
    {
        foreach (var (cue, other, cooldown) in new[] {
            (CueKind.LightAttackColossal, CueKind.LightAttackHeavy, 110),
            (CueKind.HeavyAttackColossal, CueKind.HeavyAttackHeavy, 140) })
        {
            var pulse = CueTuning.Pulse(cue, 1);
            var baseline = CueTuning.Pulse(other, 1);
            Assert.True(pulse.Light > baseline.Light && pulse.Heavy > baseline.Heavy);
            Assert.True(pulse.Left > baseline.Left && pulse.Right > baseline.Right);
            Assert.InRange(pulse.DurationMs, baseline.DurationMs + 1, Math.Min(cooldown, PulseRequest.MaxDurationMs));
            Assert.True(pulse.DurationMs * Monotonic.Millisecond < PulseQueue.MaxAge);
            bool heavy = cue == CueKind.HeavyAttackColossal;
            Assert.Equal(heavy ? new[] { 0, 38, 42, 42, 128 } : [0, 28, 32, 64, 96], pulse.For(0, PulseRoute.Pcm).Parameters);
            Assert.Equal(heavy ? new[] { 0, 136, 56, 128 } : [0, 96, 42, 96], pulse.For(0, PulseRoute.UsbRumble).Parameters);
            foreach (var impact in new[] { CueKind.DamageHeavy, CueKind.Exhausted, CueKind.ShieldBlock, CueKind.GuardCounter })
            {
                var queue = new PulseQueue();
                queue.Add(pulse, 0);
                queue.Add(CueTuning.Pulse(impact, 2), 1);
                Assert.Equal(2, queue.Peek(1)?.Request.Id);
            }
        }
    }

    private const Evidence Grade = Evidence.StaticCandidate;
    private static readonly ControlState Active = new(GameplayState.Active, true, 0, 0);

    // Selected numeric fields from the 12-12 vanilla 180 s recording, without session metadata.
    // seq us main off stance hp fp stamina primary status request selector flags offLoaded remaining
    private const string Moments = """
1 99014 3750000 30750000 oneHanded 880 140 88 0 536 0 2000000 0 0 3
1779 15571001 41070000 30750000 oneHanded 880 140 88 0 0 0 0 0 0 3
1780 15579854
1781 15592670 34070000 30750000 oneHanded 880 140 88 0 0 0 0 0 0 3
1782 15601556 34070000 30750000 oneHanded 880 140 88 0 0 0 0 0 0 3
3726 32497263 41070000 30750000 oneHanded 880 140 88 0 0 0 20100 8796093022208 0 3
3727 32505825 41070000 30750000 oneHanded 880 140 88 2 1 0 20100 8796093022208 0 3
3729 32523050 41070000 30750000 oneHanded 880 140 88 0 0 0 44032800 8796093022208 0 3
3894 33956935 41070000 30750000 oneHanded 880 140 88 0 1024 0 44032800 70368744194048 0 3
3896 33974269 41070000 30750000 oneHanded 880 140 88 0 1024 0 44032805 70368744194048 0 3
4183 36464673 41070000 30750000 twoHandedMain 880 140 88 0 0 0 14029070 0 0 3
4184 36473118 41070000 30750000 twoHandedMain 880 140 88 2 537 0 14029070 0 0 3
4222 36804738 41070000 30750000 twoHandedMain 880 140 88 0 0 0 44032800 0 0 3
4349 37907747 41070000 30750000 twoHandedMain 880 140 88 0 1024 0 44032800 70368744194048 0 3
4351 37925477 41070000 30750000 twoHandedMain 880 140 88 0 1024 0 44032805 70368744194048 0 3
4581 39923288 41070000 30750000 twoHandedMain 880 140 88 1 537 0 44032805 0 0 3
4600 40089307 41070000 30750000 twoHandedMain 880 140 88 0 1024 0 44032000 70368744177664 0 3
4757 41454387 41070000 30750000 twoHandedMain 880 140 88 0 529 524320 44032000 0 0 3
4882 42539930 41070000 30750000 twoHandedMain 880 140 88 2 1 0 14020102 0 0 3
4884 42557544 41070000 30750000 twoHandedMain 880 140 88 0 0 0 44032800 0 0 3
4895 42652433 41070000 30750000 twoHandedMain 880 140 88 0 0 0 20052 0 0 3
4896 42661141 41070000 30750000 twoHandedMain 880 140 88 0 0 0 44032800 0 0 3
5001 43575217 41070000 30750000 twoHandedMain 880 140 88 32 1024 0 44032800 70368744194048 0 3
5003 43592421 41070000 30750000 twoHandedMain 880 140 88 0 1024 0 44032805 70368744194048 0 3
5094 44387009 41070000 30750000 twoHandedMain 880 140 88 0 537 524320 44032805 16384 0 3
5412 47155024 41070000 30750000 oneHanded 880 140 88 0 536 0 0 0 0 3
5413 47163511 41070000 30750000 oneHanded 880 140 88 1 537 0 0 0 0 3
5430 47309453 41070000 30750000 oneHanded 880 140 88 0 1024 0 44032000 70368744177664 0 3
6177 53802738 41070000 30750000 oneHanded 880 140 88 2 537 0 0 0 0 3
6216 54141353 41070000 30750000 oneHanded 880 140 88 0 0 0 44032800 0 0 3
6354 55340206 41070000 30750000 oneHanded 880 140 88 0 588 0 44032801 16384 0 3
6355 55349413 41070000 30750000 oneHanded 880 140 88 0 590 0 44032800 16384 0 3
6370 55479372 41070000 30750000 oneHanded 880 140 88 0 590 0 44032801 16384 0 3
6412 55843951 41070000 30750000 oneHanded 880 140 88 524288 591 524320 44032801 16384 0 3
6784 59078156 41070000 30750000 twoHandedMain 880 140 88 0 1622 2 14029070 0 0 3
6785 59085214 41070000 30750000 twoHandedMain 880 140 88 2 1623 2 14029070 0 0 3
6823 59415881 41070000 30750000 twoHandedMain 880 140 88 0 0 0 44032800 0 0 3
6978 60762869 41070000 30750000 twoHandedMain 880 140 88 0 0 0 44032801 2251799813685250 0 3
8313 72367492 41070000 43000000 oneHanded 880 140 88 4 1 0 20100 8796093022208 0 3
8315 72385811 41070000 43000000 oneHanded 880 140 88 0 0 0 46037330 79164837199872 0 3
8371 72871536 41070000 43000000 oneHanded 880 140 88 0 0 0 46037330 70368744177664 1 3
8463 73670989 41070000 43000000 oneHanded 880 140 88 4 1 0 46037330 8796093022208 1 3
8518 74150313 41070000 43000000 oneHanded 880 140 88 0 1024 0 46037310 70368744177664 0 3
8657 75357735 41070000 43000000 oneHanded 880 140 88 4 1 0 46037300 0 0 3
8679 75550251 41070000 43000000 oneHanded 880 140 88 4 0 0 46037330 70368744177664 0 3
8716 75871614 41070000 43000000 oneHanded 880 140 88 0 0 0 46037330 70368744177664 1 3
8754 76202161 41070000 43000000 oneHanded 880 140 88 4 0 0 46037330 0 1 3
8787 76490692 41070000 43000000 oneHanded 880 140 88 0 1024 0 46037310 70368744177664 0 3
8888 77370986 41070000 43000000 oneHanded 880 140 88 0 0 0 46037330 70368744177664 0 3
8924 77684278 41070000 43000000 oneHanded 880 140 88 0 0 0 46037330 70368744177664 1 3
8980 78170323 41070000 43000000 oneHanded 880 140 88 0 0 0 46037310 0 1 3
9053 78803939 41070000 43000000 oneHanded 880 140 88 0 1024 0 46037320 70368744177664 0 3
9254 80551694 41070000 43000000 twoHandedOff 880 140 88 0 0 0 0 0 0 3
9310 81039771 41070000 43000000 twoHandedOff 880 140 88 4 1631 4 16029090 0 0 3
9356 81438608 41070000 43000000 twoHandedOff 880 140 88 0 607 0 46036010 262144 0 3
9432 82103936 41070000 43000000 twoHandedOff 880 140 88 4 520 0 46036025 262144 0 3
9528 82940527 41070000 43000000 twoHandedOff 880 140 88 4 524 0 46036010 262144 0 3
9631 83836645 41070000 43000000 twoHandedOff 880 140 88 0 607 0 46036010 262144 0 3
9666 84140159 41070000 43000000 twoHandedOff 880 140 88 1 607 1 46036020 262144 0 3
9689 84339416 41070000 43000000 twoHandedOff 880 140 88 1 0 0 46036041 70368744439808 0 3
9725 84650900 41070000 43000000 twoHandedOff 880 140 88 0 0 0 46036041 70368744439808 1 3
9739 84772540 41070000 43000000 twoHandedOff 880 140 88 1 0 0 46036041 70368744439808 1 3
9779 85119148 41070000 43000000 twoHandedOff 880 140 88 0 1024 0 46036041 70368744439808 0 3
9919 86334723 41070000 43000000 twoHandedOff 880 140 88 1 607 1 46036020 262144 0 3
9942 86534520 41070000 43000000 twoHandedOff 880 140 88 0 0 0 46036041 70368744439808 0 3
9978 86850025 41070000 43000000 twoHandedOff 880 140 88 0 0 0 46036041 70368744439808 1 3
10062 87577589 41070000 43000000 twoHandedOff 880 140 88 0 1028 0 46036041 70368744439808 0 3
11087 96482681 34070000 33260000 oneHanded 880 140 88 0 0 0 20100 0 0 3
11088 96491659 34070000 33260000 oneHanded 880 140 88 2097153 1 0 20100 0 0 3
11115 96725551 34070000 33260000 oneHanded 880 140 88 0 1024 0 429045000 16384 0 3
11197 97439103 34070000 33260000 oneHanded 880 140 88 0 1024 0 429045010 16384 0 3
11201 97473868 34070000 33260000 oneHanded 880 108 88 0 1024 0 429045010 16384 0 3
11331 98601281 34070000 33260000 oneHanded 880 108 88 34359738370 607 34359738370 429045011 16384 0 3
11358 98835425 34070000 33260000 oneHanded 880 108 88 0 0 0 506045000 0 0 3
11395 99156689 34070000 33260000 oneHanded 880 108 88 0 1024 0 506045010 70368744177664 0 3
11405 99242499 34070000 33260000 oneHanded 880 98 88 0 1024 0 506045010 70368744194048 0 3
11498 100052415 34070000 33260000 oneHanded 880 98 88 2097153 607 2097153 506045010 16384 0 3
11525 100285933 34070000 33260000 oneHanded 880 98 88 0 1024 0 429045000 16384 0 3
11610 101022715 34070000 33260000 oneHanded 880 98 88 0 1024 0 429045010 16384 0 3
11719 101971071 34070000 33260000 oneHanded 880 66 88 0 1024 0 429045010 16384 0 3
12161 105808899 34070000 33260000 oneHanded 880 66 88 4194308 537 0 0 0 0 3
12187 106036589 34070000 33260000 oneHanded 880 66 88 0 0 0 482045100 0 0 3
12316 107157821 34070000 33260000 oneHanded 880 66 88 0 1024 0 482045110 16384 0 3
12360 107541160 34070000 33260000 oneHanded 880 57 88 0 1024 0 482045110 16384 0 3
12362 107558931 34070000 33260000 oneHanded 830 57 88 0 1024 0 482045110 16384 0 3
12611 109722073 34070000 33260000 oneHanded 830 57 88 68719476744 1 0 29105 0 0 3
12638 109957133 34070000 33260000 oneHanded 830 57 88 0 0 0 416045100 0 0 3
12697 110470453 34070000 33260000 oneHanded 830 57 88 0 1024 0 416045110 70368744177664 0 3
12738 110826472 34070000 33260000 oneHanded 830 48 88 0 1024 0 416045110 70368744177664 0 3
12843 111742092 34070000 33260000 oneHanded 830 48 88 4194308 607 4194308 416045110 0 0 3
12866 111941233 34070000 33260000 oneHanded 830 48 88 4194308 0 0 416045110 0 0 3
12870 111975306 34070000 33260000 oneHanded 830 48 88 0 0 0 482045100 0 0 3
12998 113087844 34070000 33260000 oneHanded 830 48 88 0 1024 0 482045110 16384 0 3
13040 113453023 34070000 33260000 oneHanded 830 39 88 0 1024 0 482045110 16384 0 3
13042 113470436 34070000 33260000 oneHanded 780 39 88 0 1024 0 482045110 16384 0 3
13222 115044784 34070000 33260000 oneHanded 780 39 88 68719476744 5 0 29105 8796093022208 0 3
13249 115279194 34070000 33260000 oneHanded 780 39 88 0 0 0 416045100 0 0 3
13308 115795240 34070000 33260000 oneHanded 780 39 88 0 1024 0 416045110 70368744177664 0 3
13348 116145105 34070000 33260000 oneHanded 780 30 88 0 1024 0 416045110 70368744177664 0 3
13512 117575699 34070000 33260000 oneHanded 780 30 88 0 606 0 416045110 0 0 3
14552 126641968 34070000 33260000 oneHanded 780 30 88 128 537 0 20000 0 0 3
14583 126912111 34070000 33260000 oneHanded 780 30 88 0 0 0 50110 8796093022208 0 3
14626 127287267 34070000 33260000 oneHanded 721 30 88 0 1024 0 50110 0 0 3
14788 128701504 34070000 33260000 oneHanded 649 30 88 0 0 0 20101 8796093022208 0 3
14810 128894285 34070000 33260000 oneHanded 649 30 88 128 512 0 5200 16384 0 3
14894 129630024 34070000 33260000 oneHanded 649 30 88 128 0 0 5200 8796093022208 0 3
14909 129761615 34070000 33260000 oneHanded 649 30 88 0 0 0 50110 8796093022208 0 3
14987 130445625 34070000 33260000 oneHanded 649 30 88 0 1024 0 50111 0 0 3
14989 130463246 34070000 33260000 oneHanded 880 30 88 0 1024 0 50111 0 0 2
15073 131199154 34070000 33260000 oneHanded 880 30 88 0 512 0 50111 0 0 2
15369 133786422 34070000 33260000 oneHanded 821 30 88 0 536 0 20003 0 0 2
15430 134315152 34070000 30750000 oneHanded 821 30 88 0 0 0 5100 0 0 2
15614 135909644 34070000 30750000 oneHanded 821 30 88 4 1 0 20103 8796093022208 0 2
15675 136442593 34070000 30750000 oneHanded 821 30 88 0 537 0 19020 32 0 2
15776 137318829 34070000 30750000 oneHanded 821 30 65 0 536 0 120 32 0 2
15822 137718797 34070000 30750000 oneHanded 821 30 42 0 536 0 19400 32 0 2
15908 138466383 34070000 30750000 oneHanded 821 30 11 0 536 0 23120 8796093022240 0 2
16104 140164630 3750000 30750000 oneHanded 821 30 44 0 0 0 22101 0 0 2
16164 140683877 3750000 30750000 oneHanded 821 30 68 4 71 0 2029021 0 0 2
16226 141220991 3750000 30750000 oneHanded 821 30 73 0 537 0 2019020 32 0 2
16228 141237298 3750000 30750000 oneHanded 821 30 50 0 536 0 2019020 32 0 2
16399 142722711 3750000 30750000 oneHanded 821 30 37 0 536 0 2000120 32 0 2
16420 142904986 3750000 30750000 oneHanded 821 30 38 2 529 2 2019400 16416 0 2
16452 143183463 3750000 30750000 oneHanded 821 30 38 0 1024 0 270030700 16384 0 2
16485 143470016 3750000 30750000 oneHanded 749 30 38 0 1024 0 270030700 16384 0 2
16560 144120625 3750000 30750000 oneHanded 749 30 65 4 512 0 5201 16384 0 2
17058 148448062 3750000 30750000 oneHanded 749 30 88 0 536 0 2000120 32 0 2
17059 148456686 3750000 30750000 oneHanded 749 30 65 0 536 0 2000120 32 0 2
17082 148656901 3750000 30750000 oneHanded 749 30 65 2 529 2 2019400 16416 0 2
17116 148951291 3750000 30750000 oneHanded 749 30 65 0 1024 0 270030700 16384 0 2
17153 149271524 3750000 30750000 oneHanded 677 30 65 0 1024 0 270030700 16384 0 2
17206 149733255 3750000 30750000 oneHanded 677 30 85 4 512 0 5201 16384 0 2
17637 153485065 3750000 30750000 oneHanded 677 30 65 0 536 0 2000120 8796093022240 0 2
17643 153537641 3750000 30750000 oneHanded 677 30 65 2 528 0 2000120 16416 0 2
17725 154252382 3750000 30750000 oneHanded 677 30 33 0 0 0 2000120 32 0 2
17756 154522726 3750000 30750000 oneHanded 677 30 34 2 528 0 2019410 16416 0 2
17758 154540198 3750000 30750000 oneHanded 677 30 34 0 529 2 2019410 16416 0 2
17765 154600906 3750000 30750000 oneHanded 677 30 34 0 0 0 270030700 16384 0 2
17788 154801144 3750000 30750000 oneHanded 677 30 34 0 1024 0 270030700 16384 0 2
17836 155219530 3750000 30750000 oneHanded 677 30 34 0 1024 0 270030700 16640 0 2
17837 155228072 3750000 30750000 oneHanded 677 30 9 0 1024 0 270030700 16640 0 2
17840 155253789 3750000 30750000 oneHanded 677 30 9 0 1024 0 270030700 20736 0 2
17842 155271276 3750000 30750000 oneHanded 677 30 9 0 1024 0 270030700 20480 0 2
18329 159508897 3750000 30750000 oneHanded 677 30 88 0 536 0 2019020 32 0 2
18330 159517533 3750000 30750000 oneHanded 677 30 65 0 536 0 2019020 32 0 2
18393 160063992 3750000 30750000 oneHanded 677 30 68 8 1 0 2019400 0 0 2
18408 160193369 3750000 30750000 oneHanded 677 30 59 0 1024 0 2020003 274877923424 0 2
18420 160297389 3750000 30750000 oneHanded 677 30 59 0 1024 0 693040240 274877923424 0 2
18587 161751414 3750000 30750000 oneHanded 677 30 88 8 537 0 2000000 0 0 2
18602 161882059 3750000 30750000 oneHanded 677 30 78 0 1024 0 2000000 274877923424 0 2
18613 161977070 3750000 30750000 oneHanded 677 30 78 0 1024 0 693040240 274877923424 0 2
18807 163664271 3750000 30750000 oneHanded 677 30 88 8 1 0 2020100 8796093022208 0 2
18822 163793203 3750000 30750000 oneHanded 677 30 78 0 1024 0 2020100 274877923424 0 2
18832 163879743 3750000 30750000 oneHanded 677 30 78 0 1024 0 693040240 274877923424 0 2
18914 164593322 3750000 30750000 oneHanded 677 30 79 8 5 0 693040240 8796093022208 0 2
18930 164732271 3750000 30750000 oneHanded 677 30 70 0 1024 0 2020100 274877923424 0 2
18941 164827253 3750000 30750000 oneHanded 677 30 70 0 1024 0 693040240 274877923424 0 2
19561 170216746 3750000 30750000 oneHanded 677 30 88 8 583 0 2022100 0 0 2
19577 170356108 3750000 30750000 oneHanded 677 30 78 0 1024 0 2022100 274877923424 0 2
19586 170434874 3750000 30750000 oneHanded 677 30 78 0 1024 0 693040240 274877923424 0 2
19672 171181677 3750000 30750000 oneHanded 677 30 80 1 606 1 693040240 16384 0 2
19699 171417558 3750000 30750000 oneHanded 677 30 82 0 0 0 270031700 16385 0 2
19773 172059941 3750000 30750000 oneHanded 677 30 62 0 0 0 270031700 16385 0 2
""";

    private static readonly Dictionary<int, (long At, SampleReading Sample)> Data =
        Moments.Split('\n').Select(line => line.Trim().Split(' ')).ToDictionary(f => int.Parse(f[0]), Parse);

    private static (long, SampleReading) Parse(string[] f)
    {
        int N(int column) => int.Parse(f[column]);
        string Mask(int column) => $"0x{ulong.Parse(f[column]):x16}";
        long at = long.Parse(f[1]) * 10;
        if (N(0) == 1780)
            return (at, new(null, [], TelemetryIssue.InconsistentRead, 1, false));
        static WeaponClassReading Row(int id)
        {
            (ushort type, byte motion) = id switch
            {
                3750000 => ((ushort)5, (byte)25), 30750000 => ((ushort)65, (byte)48),
                41070000 => ((ushort)51, (byte)44), 43000000 => ((ushort)55, (byte)46),
                34070000 => ((ushort)61, (byte)41), 33260000 => ((ushort)57, (byte)41),
                _ => throw new ArgumentException()
            };
            return new(Grade, EquipmentState.Present, id, type, motion, WeaponClassReader.WeaponCategoryName(type), null);
        }
        static EquipmentField Hand(int id) => new(Grade, EquipmentState.Present, null, id switch
        {
            3750000 or 30750000 => 0, 41070000 or 43000000 => 1, _ => 2
        });
        var gear = new EquipmentReading(Grade, N(2), N(3), Enum.Parse<HandStance>(f[4], true), null,
            Hand(N(2)), Hand(N(3)), new(Grade, EquipmentState.Present, null, null), new(Row(N(2)), Row(N(3))));
        var vitals = new VitalsReading(Grade, new(N(5), 880, 880), new(N(6), 140, 140), new(N(7), 88, 88));
        var u = new ActionReading(Evidence.Unknown, null, null, null);
        var actions = new ActionsReading(new(Grade, Mask(8), (uint)N(9), null), u, u, u, u);
        var candidates = new ActionCandidatesReading(
            new(Grade, Mask(10), 1, new(Evidence.Unknown, N(11), 0, null, "requestContextMissing"), null),
            new(Grade, null, Mask(12), null), new(Grade, 0, -1, null), new(Grade, 1001, N(14), null),
            new(new(Grade, false, null), new(Grade, N(13) == 1, null)), new(Evidence.Unknown, null, null));
        return (at, new(new(vitals, gear, actions, candidates), [], TelemetryIssue.None, N(0) < 1780 ? 0 : 1, false));
    }

    [Theory]
    [InlineData(0, 51, 55, 65)]
    [InlineData(100, 50, 56, 67)]
    [InlineData(200, 53, 55, 69)]
    [InlineData(300, 51, 55, 65)]
    public void AlignedEpisodesMatchReleaseEdgesAndExcludeInterruptionsParriesAndAiming(
        int offset, int bow, int bolt, int shield)
    {
        var policy = new CompanionPolicy(Grade);
        var frames = new Dictionary<int, CompanionDecision>();
        var cues = new List<(int Seq, CueKind Cue)>();
        SampleReading? previous = null;
        long last = 0;
        foreach (var (seq, (at, original)) in Data)
        {
            var sample = original;
            if (offset != 0 && sample.Values is { } game)
            {
                WeaponClassReading Replace(WeaponClassReading row)
                {
                    ushort type = row.WepType switch
                    {
                        51 => (ushort)bow, 55 => (ushort)bolt, 65 => (ushort)shield, _ => row.WepType!.Value
                    };
                    return row with { BaseWeaponId = row.BaseWeaponId + offset, WepType = type,
                        Category = WeaponClassReader.WeaponCategoryName(type) };
                }
                var gear = game.Equipment;
                var rows = gear.WeaponClasses!;
                sample = sample with { Values = game with { Equipment = gear with
                {
                    MainHandId = gear.MainHandId + offset, OffHandId = gear.OffHandId + offset,
                    WeaponClasses = new(Replace(rows.MainHand), Replace(rows.OffHand))
                } } };
            }
            // Hold the selected fields between landmarks to exercise real timeouts.
            while (previous != null && at - last > 20 * Monotonic.Millisecond)
            {
                last += 16 * Monotonic.Millisecond;
                Record(policy.Observe(previous, Active, last, last));
            }
            last = at;
            previous = sample;
            frames[seq] = policy.Observe(sample, Active, at, at);
            Record(frames[seq]);
            void Record(CompanionDecision d)
            {
                foreach (var cue in d.Cues ?? [])
                    cues.Add((seq, cue));
            }
        }
        int[] At(CueKind cue) => cues.Where(x => x.Cue == cue).Select(x => x.Seq).ToArray();
        Assert.Equal(DecisionState.TelemetryGap, frames[1780].State);
        Assert.Equal(DecisionState.Baseline, frames[1781].State);
        Assert.Equal(DecisionState.Active, frames[1782].State);
        Assert.Null(frames[1782].Cues);
        Assert.Equal([3894, 4349, 4600, 5001, 5430], At(CueKind.BowRelease));
        Assert.True(frames[3726].ResetEffects && frames[3726].Triggers.Right.IsNormal);
        Assert.Equal(TriggerMode.Bow, frames[3729].Triggers.Right.Mode);
        Assert.True(frames[3894].Triggers.Right.IsNormal);
        Assert.Equal(frames[3729].Triggers.Right, frames[6354].Triggers.Right);
        Assert.Equal(frames[6354].Triggers.Right, frames[6412].Triggers.Right);
        Assert.Equal([8371, 8716, 8924, 9725, 9978], At(CueKind.BoltLatch));
        Assert.Equal([8518, 8787, 9053, 9779, 10062], At(CueKind.BoltRecoil));
        Assert.Equal(5, frames[8371].Triggers.Left.Force);
        Assert.Equal(1, frames[8518].Triggers.Left.Force);
        Assert.Equal(5, frames[9725].Triggers.Right.Force);
        Assert.Equal(TriggerSetting.Resistance(4, 2), frames[9725].Triggers.Left);
        Assert.Equal([11201, 11405], At(CueKind.SealCast));
        Assert.Equal([11719], At(CueKind.SealCharged));
        Assert.Equal([12360, 13040], At(CueKind.StaffCharged));
        Assert.Equal([12738, 13348], At(CueKind.StaffCast));
        Assert.Equal(5, At(CueKind.DamageMedium).Length);
        Assert.Equal([14989], At(CueKind.FlaskRestore));
        Assert.Equal([15776, 15822, 15908, 16228, 16399, 17059, 17637, 17725, 18330], At(CueKind.ShieldBlock));
        Assert.Equal([17836], At(CueKind.GuardCounter));
        foreach (var cue in Enum.GetValues<CueKind>().Where(c => c.ToString().StartsWith("HeavyAttack", StringComparison.Ordinal)))
            Assert.Empty(At(cue));
    }

    [Fact]
    public void ResourceAndHandEvidenceAreRequiredEvenWhenSelectorsMatch()
    {
        var policy = new CompanionPolicy(Grade);
        long at = 0;
        CueKind[] Step(int seq, Func<GameReading, GameReading>? mutate = null)
        {
            var sample = Data[seq].Sample;
            if (mutate != null)
                sample = sample with { Values = mutate(sample.Values!) };
            at += 10 * Monotonic.Millisecond;
            return policy.Observe(sample, Active, at, at).Cues ?? [];
        }
        Step(11087);
        Step(11088);
        Step(11115);
        Assert.Empty(Step(11201, g => g with { Vitals = Data[11197].Sample.Values!.Vitals }));
        Step(14583);
        Assert.DoesNotContain(CueKind.FlaskRestore, Step(14989, g => g with
        {
            ActionCandidates = g.ActionCandidates! with { Flask = new(Grade, 1000, 2, null) }
        }));
        Step(15675);
        Assert.DoesNotContain(CueKind.ShieldBlock, Step(15776, g => g with
        {
            Vitals = g.Vitals with { Hp = new(750, 880, 880) }
        }));
        Step(8315);
        Assert.DoesNotContain(CueKind.BoltLatch, Step(8371, g => g with
        {
            ActionCandidates = g.ActionCandidates! with
            {
                BoltLoading = new(new(Grade, true, null), new(Grade, false, null))
            }
        }));
    }

    [Fact]
    public void PhysicalPressAfterArmingAllowsRecoilAndImmediateSofteningButHeldGearSwapLocks()
    {
        var policy = new CompanionPolicy(Grade, requireRelease: true);
        var scheduler = new OutputScheduler(true, requirePhysicalInput: true);
        var frames = new CompanionFrames();
        CompanionDecision Send(int ms, int seq, bool pressed)
        {
            long at = ms * Monotonic.Millisecond;
            var control = Active with { LeftInput = pressed ? 180 : 0,
                InputStamp = new(pressed ? 2 : 1, at, at + 80 * Monotonic.Millisecond) };
            var result = policy.Observe(Data[seq].Sample, control, at, at);
            if (result.State == DecisionState.Active)
                scheduler.Accept(frames.Active(result, control, at));
            return result;
        }
        for (int ms = 10; ms <= 100; ms += 10)
            Send(ms, 8371, false);
        var armed = scheduler.Pending(100 * Monotonic.Millisecond);
        Assert.Equal(5, armed.Left?.Force);
        scheduler.MarkSent(armed, 100 * Monotonic.Millisecond, null);
        Assert.Equal([CueKind.BoltRecoil], Send(150, 8518, true).Cues);
        var shot = scheduler.Pending(150 * Monotonic.Millisecond);
        Assert.Equal(1, shot.Left?.Force);
        Assert.NotNull(shot.Pulse);
        var swap = Send(160, 11087, true);
        Assert.True(swap.Triggers.Left.IsNormal && swap.Triggers.Right.IsNormal);
        Assert.Null(scheduler.Pending(160 * Monotonic.Millisecond).Pulse);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("focus")]
    [InlineData("epoch")]
    [InlineData("gap")]
    [InlineData("gear")]
    [InlineData("stance")]
    [InlineData("input")]
    [InlineData("bolt")]
    public void NoRecoilAcrossMissingEvidenceOrRearming(string reason)
    {
        var policy = new CompanionPolicy(Grade, requireRelease: true);
        var loaded = Data[8371].Sample;
        var game = loaded.Values!;
        var gear = game.Equipment;
        var empty = Data[8518].Sample;
        long at = 0;
        CompanionDecision Step(SampleReading sample, ControlState? control = null)
        {
            at += 17 * Monotonic.Millisecond;
            return policy.Observe(sample, control ?? Active, at, at);
        }
        Step(loaded);
        Step(loaded);
        Assert.Equal(5, Step(loaded).Triggers.Left.Force);
        var interrupt = reason switch
        {
            "menu" => Step(loaded, Active with { Gameplay = GameplayState.Menu }),
            "focus" => Step(loaded, Active with { Foreground = false }),
            "epoch" => Step(loaded with { Epoch = 2 }),
            "gap" => Step(Data[1780].Sample),
            "gear" => Step(Data[1].Sample with { Epoch = 1 }),
            "stance" => Step(loaded with { Values = game with { Equipment = gear with { Stance = null } } }),
            "input" => Step(loaded, Active with { LeftInput = null }),
            _ => Step(loaded with { Values = game with { ActionCandidates = null } })
        };
        if (reason is "stance" or "input")
        {
            Assert.True(interrupt.Triggers.Left.IsNormal);
            Assert.True(interrupt.Triggers.Right.IsNormal);
        }
        for (int i = 0; i < 5; i++)
            Assert.DoesNotContain(CueKind.BoltRecoil, Step(empty).Cues ?? []);
    }

    [Fact]
    public void NoStaminaSpendNeededAndForeignBoltDoesNotAffectShield()
    {
        var sample = Data[1].Sample;
        var game = sample.Values!;
        var policy = new CompanionPolicy(Grade, requireRelease: true);
        for (int i = 1; i < 8; i++)
        {
            var input = Active with { RightInput = i < 4 ? 100 : 0 };
            var row = game with { ActionCandidates = i == 7 ? Data[8371].Sample.Values!.ActionCandidates : null };
            long at = 17 * i * Monotonic.Millisecond;
            var d = policy.Observe(sample with { Values = row }, input, at, at);
            Assert.Null(d.Cues);
            Assert.Equal(i >= 6 ? 3 : 0, d.Triggers.Right.Force);
            Assert.Equal(i >= 6 ? 2 : 0, d.Triggers.Left.Force);
        }
    }

    [Theory]
    [InlineData(50, 2, 6, 3, 2)]
    [InlineData(51, 2, 7, 5, 4)]
    [InlineData(53, 3, 8, 7, 6)]
    public void NativeBowStaysArmedUntilShotAndWaitsForFreshRelease(int type, int start, int end, int force, int snap)
    {
        var expected = new TriggerSetting(TriggerMode.Bow, start, end, force, snap);
        Assert.Equal(expected, expected.Clipped());
        Assert.Equal([0, 2, 14, start, end, force, snap], Protocol.Trigger(0, TriggerSide.Right, expected).Parameters);
        var policy = new CompanionPolicy(Grade, requireRelease: true);
        var scheduler = new OutputScheduler(true, requirePhysicalInput: true);
        var frames = new CompanionFrames();
        OutputBatch Step(int ms, int seq, int input, TriggerSetting desired)
        {
            long at = ms * Monotonic.Millisecond;
            var control = Active with { RightInput = input, InputStamp = new(1, at, at + 80 * Monotonic.Millisecond) };
            var sample = Data[seq].Sample;
            var game = sample.Values!;
            var gear = game.Equipment;
            var rows = gear.WeaponClasses!;
            var row = rows.MainHand with { BaseWeaponId = 41020000, WepType = (ushort)type,
                Category = WeaponClassReader.WeaponCategoryName((ushort)type) };
            gear = gear with { MainHandId = row.BaseWeaponId, WeaponClasses = rows with { MainHand = row } };
            game = game with { Equipment = gear, ActionCandidates = seq == 3726 ? null : game.ActionCandidates };
            var decision = policy.Observe(sample with { Values = game }, control, at, at);
            Assert.Equal(desired, decision.Triggers.Right);
            if (decision.State == DecisionState.Active)
                scheduler.Accept(frames.Active(decision, control, at));
            return scheduler.Pending(at);
        }
        for (int ms = 10; ms < 100; ms += 10)
            Step(ms, 3726, 0, ms < 40 ? default : expected);
        var armed = Step(100, 3726, 0, expected);
        Assert.Equal(expected, armed.Right);
        scheduler.MarkSent(armed, 100 * Monotonic.Millisecond, null);
        Assert.Null(Step(110, 3727, 180, expected).Right);
        for (int ms = 120; ms < 1200; ms += 20)
            Assert.Null(Step(ms, 3729, 200, expected).Right);
        var shot = Step(1200, 3894, 200, default);
        Assert.Equal(TriggerSetting.Normal, shot.Right);
        Assert.NotNull(shot.Pulse);
        scheduler.MarkSent(shot, 1200 * Monotonic.Millisecond, null);
        for (int ms = 1220; ms <= 1280; ms += 20)
            Assert.Null(Step(ms, 3726, 180, default).Right);
        Assert.Null(Step(1285, 3726, 180, expected).Right);
        Assert.Null(Step(1320, 3726, 180, expected).Right);
        Assert.Null(Step(1330, 3726, 0, expected).Right);
        Assert.Null(Step(1359, 3726, 0, expected).Right);
        Assert.Equal(expected, Step(1360, 3726, 0, expected).Right);
    }

    [Fact]
    public void SpecialProfilePrecedesFamilyOnlyForMatchingKey()
    {
        var special = new Loadout.Profile(WeaponClass.Bow, TriggerSetting.Bow(1, 5, 2, 2));
        var overrides = new Dictionary<int, Loadout.Profile> { [41020000] = special };
        Assert.Equal(special, Loadout.Resolve(41020000, "bow", overrides));
        Assert.Equal(TriggerSetting.Bow(2, 7, 5, 4), Loadout.Resolve(41030000, "bow", overrides).Setting);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 1)]
    [InlineData(5, 3)]
    [InlineData(7, 5)]
    [InlineData(13, 2)]
    [InlineData(21, 2)]
    [InlineData(65, 2)]
    [InlineData(67, 3)]
    [InlineData(69, 4)]
    [InlineData(87, 0)]
    [InlineData(999, 0)]
    public void OffhandProfilesRequireKnownTypeAndStance(int type, int force)
    {
        var row = new WeaponClassReading(Grade, EquipmentState.Present, 11110000, (ushort)type, 10,
            WeaponClassReader.WeaponCategoryName((ushort)type) ?? "unknown", null);
        var gear = Data[1].Sample.Values!.Equipment with { OffHandId = row.BaseWeaponId,
            WeaponClasses = new(WeaponClassReading.Unknown(null, "missing"), row) };
        TriggerPlan Plan(EquipmentReading equipment) => Loadout.Read(equipment, Grade)
            .Plan(Grade, new(50, 88, 88), equipment.WeaponClasses);
        Assert.Equal(type is 65 or 67 or 69 ? force : 0, Plan(gear).Left.Force);
        Assert.True(Plan(gear).Right.IsNormal);
        Assert.True(Plan(gear with { Stance = null }).Left.IsNormal);
        var both = Plan(gear with { Stance = HandStance.TwoHandedOff });
        Assert.Equal(force, (type is 65 or 67 or 69 ? both.Left : both.Right).Force);
    }

    [Fact]
    public void UnrecognizedDrawPhaseKeepsNativeBowWithoutReleaseCue()
    {
        var policy = new CompanionPolicy(Grade);
        long at = 0;
        foreach (int seq in new[] { 3726, 3727, 3729, 3894, 3896 })
        {
            var sample = Data[seq].Sample;
            var game = sample.Values!;
            var actions = game.ActionCandidates!;
            var request = actions.Requests!;
            if (seq is 3729 or 3894)
                actions = actions with { Requests = request with { Context = request.Context! with { Selector = 999 } } };
            at += 20 * Monotonic.Millisecond;
            var frame = policy.Observe(sample with { Values = game with { ActionCandidates = actions } }, Active, at, at);
            Assert.Equal(TriggerMode.Bow, frame.Triggers.Right.Mode);
            Assert.DoesNotContain(CueKind.BowRelease, frame.Cues ?? []);
        }
    }
}
