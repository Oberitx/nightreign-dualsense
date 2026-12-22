namespace NightreignDualSense.Telemetry;

internal static class NightreignBuild
{
    public static readonly string DefaultImage = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Steam\steamapps\common\ELDEN RING NIGHTREIGN\Game\nightreign.exe");

    // These locations apply to this disk hash only. The anchors below were read from the installed PE.
    public static readonly BuildProfile Supported = new(
        "nightreign.exe", new Version(1, 3, 3, 0), 118835320,
        "9545E8732919BB6A63904CB73223641B3C4F9A67869BE5722612ACCA413E8B3A",
        new TelemetryLayout(
            WorldSlot: 0x3c0f0a8,
            LocalPlayer: 0x174e8,
            WorldVtable: new(0x2c1b930, 0x517610),
            PlayerVtable: new(0x2c307f8, 0x6771b0,
                new VtableSlot(0x190, 0x66c6e0), new VtableSlot(0x240, 0x4d2bf0),
                new VtableSlot(0x248, 0x4d2be0), new VtableSlot(0x278, 0x66b060)),
            Vitals: new(0x1b8, 0, 8, new(0x2c10b88, 0x429c00), 0x140, 40, 0, 16, 28, 12),
            Requests: new(16, 8, new(0x2c0c808, 0x3ea4c0), 0x50, 0x20, 0x120),
            Equipment: new(
                PlayerDataPointer: 0x5a0, PlayerDataType: new(0x2be6e28, 0x209450),
                EmbeddedEquipment: 0x1d8, EquipmentType: new(0x2be4970, 0x1efbf0), Owner: 0x2f8,
                RuntimeAssemblyPointer: 0x670, MainSelector: 8, OffSelector: 4, ParamRows: 0x9c,
                SlotsPerHand: 3, MaxWeaponId: 0x0ffffffe, Grip: new(0, OneHanded: 1, TwoHandedOff: 2, TwoHandedMain: 3))),
        [
            new("world consumer", 0x8251c9, "488b0dd89e3e034885c97411"),
            new("local-player comparison", 0x3d4180, "488b0521af83034885c0740c483988e8740100"),
            new("data module slot", 0x3de996, "4c8bc333d2488b8fb8010000e859f00e00"),
            new("indexed bag slots", 0x4cda14, "488d1cc1488b0cc1"),
            new("module owner", 0x42bf39, "48895108"),
            new("data module type", 0x425a7a, "488d0507b17e02488907"),
            new("HP bounds", 0x427d56, "899144010000448b8140010000"),
            new("FP bounds", 0x427db0, "899154010000448b8150010000"),
            new("stamina bounds", 0x427e00, "899160010000448b815c010000"),
            new("request module slot", 0x3debda, "4c8bc3ba10000000488b8fb8010000e812ee0e00"),
            new("request module self-pointer", 0x3e8b02, "488d7b5048897c244048891f"),
            new("primary request mask", 0x3e925a, "48d3e049854020"),
            new("request status", 0x3e93f8, "498b41508b8820010000"),
            new("PlayerIns player-data getter", 0x66c6e0, "488b81a0050000c3"),
            new("PlayerGameData constructor type", 0x2087ea, "488d0537e69d02488901"),
            new("embedded EquipGameData", 0x20881b, "488d8fd8010000440fb6c6488bd7e8a26dfeff"),
            new("EquipGameData constructor type", 0x1ef5f6, "488d0573539f02488901"),
            new("EquipGameData owner", 0x1ef65f, "4989bef8020000"),
            new("PlayerIns runtime ChrAsm initialization", 0x666be6, "488bc8e8d2a3d1ffeb03498bc748898670060000"),
            new("PlayerIns initializes ChrAsm from player data", 0x666c1c, "488b96a0050000488b8e70060000e811b8d1ff"),
            new("inline ChrAsm copy source", 0x382440, "4885d2740c4881c270020000e99ffcffff"),
            new("PlayerIns action-side ChrAsm getter", 0x4d2be0, "488b8170060000c3"),
            new("PlayerIns weapon-category ChrAsm getter", 0x4d2bf0, "488b8170060000c3"),
            new("named right and left weapon-category dispatch", 0x2deaea, "83fb01488bc80f95c283c2fee8c52d0a00"),
            new("hand selector array load", 0x4cd79e, "8b449904"),
            new("selector switch entries for -2 and -1", 0x3812f0, "49123800c6123800"),
            new("off-hand even slots", 0x381249, "33d2e810c51400448bc04503c0"),
            new("main-hand odd slots", 0x3812c6, "ba01000000e890c41400448d044501000000"),
            new("three weapon slots per hand", 0x410826, "41ffc7b8abaaaaaa41f7e7d1ea8d0452442bf8"),
            new("selected parameter row accessor", 0x3818c9, "e852f9ffff4863d08b84939c000000"),
            new("parameter ID and empty-slot normalization", 0x38222b,
                "448b40104181e0ffffff0fb8ffffffff4181f8ffffff0f410f45c08984ae9c000000"),
            new("default grip", 0x4cd740, "c70101000000"),
            new("one-handed consumer", 0x41057c, "4183fe010f8478020000"),
            new("PlayerIns grip getter", 0x66b060, "488b81700600008b00c3"),
            new("PlayerIns two-handed predicate", 0x668880, "498b8e700600008bf08b11498b8e9001000083ea0283fa01400f96c7"),
            new("off-hand two-handed consumer", 0x4104d1,
                "448b304183fe020f8597010000488b07488bcf41b401ff9048020000488bc88d56fee8c813f7ff"),
            new("main-hand two-handed consumer", 0x410675,
                "4183fe030f85d1feffff488b07488bcf41b401ff9048020000488bc8418d56fce82612f7ff")
        ]);

    // Optional observation-only profile. Store hashes of the verified instruction windows.
    public static readonly BuildProfile MenuTrace = Supported with
    {
        MenuCalibration = new(
            new(0x3c10a98, 0x10, new(0x2c23330, 0x566d40),
            [
                new(37, "Pause singleton allocation and publication", 0xc33115, 39,
                    "3F16A8C07B66D090098F17FF2D9761B3BE64E31B7CD31770EE166F373BF78529"),
                new(38, "Pause constructor vtable and raw byte initialization", 0x566ce0, 20,
                    "DC99F4C5A546A3A338D556D999BE032EB61530D6157898641C7750A32CAC292E"),
                new(39, "Pause byte 08 consumer", 0x9dae31, 26,
                    "7C42898F2830A36835FB458AE5321933CC268D5A77A739DCD0EBF29088E2A027"),
                new(40, "Pause byte 09 writer", 0xc33180, 16,
                    "F0F015EA32B627B36EE21BC52ADE39A41A1856F759D70E8B21A668C0E88C9316"),
                new(41, "Pause update invocation", 0xc35d37, 17,
                    "1C9AC1FAD07CBEF5DA7C27A429EE24245F89BA252FE05C75F9AAB2EF6F28985E"),
                new(42, "Pause byte 08 clear", 0x566ea6, 7,
                    "D5C1B9850A3EB0EA0A5DCD778F71902A7C9DB09F3C128DC8C1D56FE20765B558"),
                new(43, "Pause byte 09 branch and menu lookup", 0x566eea, 22,
                    "557AD7DF0A85A66CEED38DF0BC3E98271926860CC6F53B0A8CF0D056A52CE6EA"),
                new(44, "Menu flag 18 test in pause update", 0x566f27, 17,
                    "1B08BD72E50BCA66A03578B653A04AAB367484CABC2F87B3C51B3FB19C225C78"),
                new(45, "Pause byte 08 set", 0x566f76, 4,
                    "8D461E6AA2F9C53FD7C4F2C6B9331FAE1740A7325EE316D1CF33F7507EC1F43E"),
            ]),
            new(0x3c149d8, 0x8d0, new(0x2c3ad00, 0x7b46e0),
            [
                new(46, "Menu singleton allocation and publication", 0xf34c7f, 40,
                    "82D3B87356983B7B39CFB93DB6A6D999E7E5B642DD982F5DC15F5B8D9D4F6180"),
                new(47, "Menu constructor type and raw flag initialization", 0x7b3d49, 45,
                    "A04452E6D3AC5D8DA4AD901045850E0EA41DE9131E1ABB6C2F1A21B77D712BEF"),
                new(48, "Menu flags 48 independent consumer", 0x3b7189, 20,
                    "90AA62B97073A87251CA925D565F29F56D1C18CFF29D13183DB10D8F1289D420"),
                new(49, "Menu byte 42 consumer", 0x87fec3, 13,
                    "6D283617B964B90BC2CA0BBA7146F827AC6D3EA71203E0EA2929BD88AB78FC14"),
            ]))
    };

    private static readonly WeaponParamLayout WeaponLayout = new(0x3c28880,
        RepositoryType: new(0x2cb1e08, 0xea0390), ResourceType: new(0x2cade48, 0xe6a470),
        FileType: new(0x32ec910, 0x280bdb0, new VtableSlot(8, 0x12ff60)),
        DataVersion: 6, RowSize: 0x2a8, MotionCategoryOffset: 0xe7, WepTypeOffset: 0x1a6);

    private static readonly TraceDefinition<WeaponParamLayout> WeaponTrace = new(WeaponLayout,
        [
            new(50, "weapon motion category consumer", 0x2bdee9, 22, "B59A995EAFC5AD531BFB5BFBCF780967C85CD50C72E3F8E9C69FC8826690088C"),
            new(51, "weapon type consumer", 0x57c77c, 22, "5A528F87C43F4441E91387F4F216451B51BBD95774656083B6973F0A3ACC3853"),
            new(52, "base weapon ID and repository slot", 0xea7fe9, 35, "6D2CA014FA58BF10A6BE5E328CCAB73A2766201741AC7598753D5662FEF8120B"),
            new(53, "parameter resource and sorted row lookup", 0xea803a, 237, "364820468E91F8FD9D20056689B575D408DC80F561DE40EC25A226FB50D712F0"),
            new(54, "parameter resource slot accessor", 0xe9e680, 47, "512A0DBC0ED69CF7A12A3518B6573AFF5826117E08F6C368CCA7DFC82AAFAF36"),
            new(55, "parameter row count and descriptor IDs", 0xea821d, 95, "BE2677E51407A167B99AEA4FB7044AF61C895F7F52D5C24B4062022408171DC5"),
            new(56, "parameter file object construction", 0x12fb5a, 28, "47BB062496AB1FEDDC9A5A0C242978A60D36F44904896011CEAFBAEFDF927491"),
            new(57, "parameter resource subtype and file binding", 0xe69e88, 24, "5FF139AE622EDBB6219638D2460E1BD188171C66EF81371DF59A96472D883B5E"),
            new(58, "parameter extent, raw header copy and index allocation", 0x280beba, 114, "B776CEE95E919B650A7759F1648430E0534810F01EA0333D5BD6A3840E0268CB"),
            new(59, "parameter type string offsets", 0x280bf2c, 93, "65A936604FCAAABD81D4216241CE13E8760A2474821DF2692F5A948DB0252723"),
            new(72, "solo parameter resource publication", 0xe9e932, 75, "8DC77052635F073D5CDED99EA8AA09B0E733A449374B3B3672BC70044D7C3BD7"),
            new(73, "solo resource kind initialization", 0x6f2451c, 19, "1478D3446AD9C52707550BB65B29E2540FBCFAD1BE7BCA61586425D2DD44F08B"),
            new(74, "solo resource kind assignment", 0xe6a3ad, 17, "7AF7F590DADD53FF321909AE2265B6CA7D02CCD9CF0555B53AA4D1FC8407CF49"),
            new(75, "parameter sorted index entries", 0x286ad1d, 54, "CF68A338DFE55402C0EC1474E28DD812EF8FB3091C71EA91845539EF9361028C"),
            new(76, "parameter index sentinel", 0x286ada4, 16, "3DBB2C59098D804CF40D2304E482752E3DA15E1E4730945C80EA8CC3663E9EF4"),
            new(77, "parameter index entry count", 0x70a9414, 10, "69F09FBC55B53C34051073A357E97F29B0445359EC7097007B1CE7E96F7389E0"),
        ], [WeaponLayout.RepositoryType, WeaponLayout.ResourceType, WeaponLayout.FileType], WeaponLayout.RepositorySlot);

    private static readonly ActionTraceLayout ActionLayout = new(Supported.Layout.Requests!,
        new(1, 8, new(0x2c0c6d0, 0x3e8900)), new(47, 8, new(0x2c147e0, 0x48ffe0)));

    private static readonly TraceDefinition<ActionTraceLayout> ActionTrace = new(ActionLayout,
        [
            new(60, "context request mask and selector", 0x3e9274, 114, "335ADF93A8A9B00F635ABB3B6613937758F2A6DB59E131BE258DE068FC8887EC"),
            new(61, "request vector construction", 0x3e8b02, 71, "FFB894C02E9902CE764EFF2FE1450F8D39277C961D897452D8D2673CF0517734"),
            new(62, "request vector bounds representation", 0x3e8cd2, 22, "0C04E849A55D1AD8099ABA8438C69ECE6424893065F0E809FC127B920D4D968A"),
            new(63, "request route flag initializer", 0x3e8c30, 7, "80B69CAE9043A473E7876D7311AF4B39D96133A4DECB0B79D130FB3E42931706"),
            new(64, "request action flag route", 0x3e91bc, 23, "EF6876E9B7A04DF3B3499DDDA944A2DFE263FA4E307232BA4FC67C6D68DE5147"),
            new(65, "action flag slot", 0x3de92c, 20, "065462BCAA4F39077A3C4E63A29D50CB9C439DCCF2CD24DD244080284F14D23F"),
            new(66, "action flag type and initialization", 0x3e7317, 47, "F9A7DB95A71BB1BA57FB3DEE3A3B758E5E4C51B11D282CE3C10478930A50C804"),
            new(67, "action flag consumer", 0x435f06, 24, "3176656EA13409C88586364FE408A3D8E90C7BB48D87233BDA078ADFD0156948"),
            new(68, "throw counter slot", 0x3def10, 58, "14C98EE772445F028FC8FEE5CEE6DC441FED3EF7B45F20B478219AFBC978B719"),
            new(69, "throw counter type and initialization", 0x48fcdd, 30, "7531149D9FC97073E4D06B16159481D7CD143FEA7F89E804FD7A6AEF4F6890B1"),
            new(70, "throw counter state writers", 0x48ff40, 47, "19A68F3069A627D4E080704076BB4B374529D63032D235D341B9023FB6A1C3D8"),
            new(71, "throw code routing into counter", 0x436094, 44, "1E6D725D36AB66D5543BA578B7C43CEB8366D0FB8F0C7C9D198091A5B040DA1C"),
        ], [ActionLayout.Flags.Type, ActionLayout.ThrowCounter.Type]);

    // Weapon capability bytes remain exclusive to telemetry-log.
    private static readonly TraceDefinition<WeaponParamLayout> LogWeaponTrace = WeaponTrace with
    {
        Layout = WeaponLayout with { IncludeCapabilities = true },
        Anchors =
        [
            .. WeaponTrace.Anchors,
            new(117, "catalyst weapon param capability flags", 0x3b8036, 42, "C45EFD2FC7DA81D838965F44B73C4B2A95C0514B57696836D5EEA2B169D299C4"),
            new(126, "weapon param and instance sword art ID resolver", 0x6a21f6, 38, "2BBB7BF1DABEB115BC6CC7CD38F185C835FAC653EE7B2475D4D0FD02BA41AFF0"),
        ]
    };

    private static readonly ActionModules Modules = new(
        new(18, 8, new(0x2c12320, 0x444b00)),
        new(12, 8, new(0x2c12f08, 0x4571d0, new VtableSlot(0x18, 0x456e50), new VtableSlot(0x20, 0x457150))),
        new(3, 8, new(0x2c10678, 0x417b90)),
        new(34, 8, new(0x2c14710, 0x48fcb0)),
        new(0x29, 8, new(0x2c142c0, 0x48c3b0)));

    private static readonly VtableDefinition HeroTable =
        Supported.Layout.PlayerVtable with { AdditionalSlots = [new VtableSlot(0x178, 0x66c320)] };

    private static readonly TraceDefinition<ActionTraceLayout> LogActionTrace = ActionTrace with
    {
        Layout = ActionLayout with { Modules = Modules },
        Tables = [.. ActionTrace.Tables, Modules.HitStop.Type, Modules.Magic.Type, Modules.TimeAct.Type,
            Modules.SwordArts.Type, Modules.Skill.Type,
            HeroTable],
        Anchors =
        [
            .. ActionTrace.Anchors,
            new(103, "hit stop slot assignment", 0x3deaf5, 37, "F135A7A7074F03D24470488837A5D9809580F8790D5552BD73CB64FF0EC4507A"),
            new(104, "hit stop wrapper size and ctor call", 0x42c705, 34, "6DFF9F8A1ABBA78688FECDD35B288F6BAF857F605556E476E0047CAED3BD94F1"),
            new(105, "hit stop type and initial fields", 0x4442d0, 64, "EB8342962A0B0CE6773C73241A420B383C1CAD8FAFF8CCD0A0F5265B59B7F6AA"),
            new(106, "hit stop trigger field writers", 0x4444f0, 73, "677AEC8ACFD841F8305ED4091D4FF4A6F07C6A76EC0CFAB1CC83B9DA40148A1C"),
            new(107, "hit stop tick stage and remaining countdown", 0x444850, 128, "C163412A969CBEE052FF6B13044D3A67BC053C8B43A8DB03AB8BBD56EE388D04"),
            new(108, "action request rising edge and prevHeld masks", 0x3e9a3f, 60, "B491D7CECEF59C2E75663960708BF5309BEB48C7C30E94BD8BB91E29A8B1D848"),
            new(109, "action request R1 R2 L1 L2 hold timer accumulators", 0x3e9a7b, 140, "46376611B9A92D4209457761BF5909326AF357DFAB6B9C6A3561B9D5A3003C1C"),
            new(110, "action request end of tick prevHeld latch", 0x3ea19a, 34, "4DF06C8AC7EA7BE3DF40E19DA6FC3BE72705FA6409A36C1511A3A187F0A81A3A"),
            new(111, "player magic slot 12 assignment", 0x673284, 65, "24EB64C8814B24A9E929F016A4BE37DF13D1DFE9F016B236A7BDAD6152AB40C8"),
            new(112, "player magic type and default IDs", 0x456c70, 45, "9C8173F54C6D8A881369F842252AC5FADC250E48EDE7006E04D2B49D1DE232BD"),
            new(113, "player magic base vtable and active ID", 0x456670, 45, "073C011C92D6D8CFFEEB12600298F2963FEBE6A2B8082697D9D7ACDFBFF8E192"),
            new(114, "player magic active ID getter and MagicParam selector byte", 0x456e50, 12, "7F9B6D65D9C9DD7FBE3F24399E4268D3C4C8A016FACD362334967BC2CF308087"),
            new(115, "MagicParam motion category byte reader", 0x456870, 70, "392E9F3265A8B70C58F1124533CCD5035F5BE5E49B623D6611B0B0EFB252F582"),
            new(116, "HKS magic selector formula from motion byte", 0x402793, 56, "71C61E16CF5CC6AB956B8EA0B5BA189A15F9189DF893227CB17B696926E5684C"),
            new(118, "time act slot 3 assignment", 0x3dea8b, 37, "AB6CDB6E969B8FE3D0FB7E6690C081D278D6A251126032D9B55B6187E3F28C83"),
            new(119, "time act wrapper size and ctor call", 0x42cb65, 36, "7DC1DBD8ADAA6D7BB9FA77D985C2AF5E023C2FBA4A8EE480226E0685BCA6053F"),
            new(120, "time act ring buffer consumer", 0x4174af, 90, "0763894A434E8E99F158435A8F29BC1C057A56DD1874AC2ACBF9B35672555283"),
            new(121, "sword arts slot 34 assignment", 0x3ded57, 58, "37BD20DFF601DE7BF2091041710A06B578317F91AE31A8E90907A644F0CFDE4E"),
            new(122, "sword arts type and FP cost defaults", 0x48f430, 49, "A1E9824AFA5E67FC235B7E39BBD119400C0D1A67AEFEAE91B0DB761F1BC2FE14"),
            new(123, "sword arts insufficient FP writer from vital FP", 0x48fa90, 130, "E85671CEF01DA968FA2DB9FE44E5D6C7648AAAC2D0EE9634421612D712A3888A"),
            new(124, "sword arts no skill fallback and motion word reader", 0x48f7e9, 102, "EA45D7622EB5CC0E46F99ACD1B6DF2CB1CA0C0B845C7F40F746A14A1A0879ED4"),
            new(125, "HKS sword art selector formula", 0x4027cf, 50, "7F604F01287BF5623724C876BB8F0249DA05FFF5061C24746541B7FDE9EC6498"),
            new(127, "hit stop trigger stage and duration store", 0x44464a, 84, "CE757B93D52F0043B046208E9F47DB4D8DD9D2FC56DE57360EF6A5CA887591D0"),
            new(128, "action flag 30 consumer in HKS", 0x3f93df, 32, "5D38537F3620563957390212D2BEC2E2E37C972D9C39FB35C6567C5ECF3AB36C"),
            new(129, "HKS active guard stance state", 0x4026fc, 32, "94A4E1B778F448A912E01AB275FAC1B96BC0B8D50DAB4E1CBB0A48968F765F0D"),
            new(130, "PlayerIns HeroId getter (vt+0x178 to PlayerGameData+0xc7)", 0x66c320, 20, "80320B16DF99CB1DD07BDB884DFB21E59C47ADDAE54AEF835A7259DFEB2E26BF"),
            new(131, "HeroId 1..10 range check (cmp cl, 9)", 0x3d1ea1, 34, "63F815DCA3366BCD32D78373B417A9FD8D02BAD7953BA69874DFB2621B16630A"),
            new(132, "CSChrSkillModule slot 0x29 assignment", 0x6734d9, 45, "83EFB5848581E46F999F45B92FD378E3EC85397CF625A3648D8D8720337A6839"),
            new(133, "CSChrSkillModule ctor vtable and field defaults", 0x48b443, 47, "93E10F2F47D227F6D410E71A05E6BDC352CDEE617C3CF90F5C2DDAC884450360"),
            new(134, "CSChrSkillModule init from HeroParam (slot 0xda)", 0x48b9f4, 98, "BBF8A44C7F07ABDDBBA3D5A7E13B6298C130167E5629B940F15ED5F97E80F746"),
            new(135, "CSChrSkillModule cooldown elapsed/max and charge tick", 0x48c032, 90, "B759A7D47548EE6565B5ECE4C4D2615F8736B923F22841AC159012F54F066773"),
            new(136, "CSChrSkillModule remaining cooldown getter", 0x48b75d, 20, "1ED3161EF6B0E8478A6C3B854E65B97C0576F5800286753AA7A0E942EDE1AE0E"),
            new(137, "CSChrSkillModule max cooldown getter", 0x48b7c0, 11, "0147094B2FF25ECAE9F3344F1F7514D1D4FC6F9BF094B607B66817CE6760634F"),
            new(138, "CSChrSkillModule ultimate percent getter (cur/max*100)", 0x48b89b, 26, "338B4ECFB945ACE4CF06D9061AB18674993BD94E5DC5C51FCEF69713E7D890D6"),
            new(139, "CSChrSkillModule skill ready charge check (+0x20 > 0)", 0x48badd, 13, "C2800A941EC7C7CB3D2DD2AB76B3B2961B1AFDB68190064B9CD39B073A4CD238"),
            new(140, "CSChrSkillModule ultimate ready check (+0x14 >= +0x18)", 0x48bb5d, 18, "3C8759B9617DE8C5E1867ECEA0F4856D08D182DBDF4AFE35198F1D40DEA2D020"),
            new(141, "CSChrSkillModule flags +0x30 update (bits 0/1/4)", 0x48c100, 74, "AE05926D7ACF4323190D4D444874B3448587A940CAD36E45395C188D5BE7BA5F"),
            new(144, "ActionRequest Triangle+L2 / Triangle+R2 set bits 16 / 17", 0x3b76a4, 94, "D4B4D22A97EB42F4980B5F38D984515433BDFD6C93CE6CE2E571C380DCB11DAF"),
            new(145, "ActionRequest Triangle modifier hold helper (padBtn 0x0c)", 0xf71800, 22, "E3E2DCE600A3F54DE3E285A3EF4BCBF67EF26ED6769F392D976348AB80E11EE9"),
            new(147, "ActionRequest hold timer array +0xb8..+0xfc (0..17)", 0x3e90d0, 22, "B90B1CAD2BE18E3857ECF97081880FB85F9FB05C3FEC8875028B877CCE383517"),
            new(148, "ActionRequest bit 4 hold accumulator (+0xc8)", 0x3e9b07, 35, "30962148D36BDF8E66FCF82FFD770B1537D947D008C95F6FC1C18146DB28989A"),
            new(149, "ActionRequest bit 16 / 17 hold accumulators (+0xf8/+0xfc)", 0x3e9cc6, 76, "2F0F0D27E5136C4DB8D1AE2C81380EEA6690FD8174B7A2C1D7A46E139E592843"),
        ]
    };

    private static readonly VtableDefinition PlayerPredicate = Supported.Layout.PlayerVtable with
    {
        AdditionalSlots = [new(0x118, 0x4d2f00)],
    };

    private static readonly FlaskLayout FlaskSlot = new(0x1c8, new(0x2be4a40, 0x1f4f90), 0x2d0, 0x2e0);
    private static readonly TraceDefinition<FlaskLayout> FlaskTrace = new(FlaskSlot,
        [
            new(78, "HKS current flask count branch", 0x3faa17, 49, "5177F2959C87AA80986198E8D584CA6D5A68ADE92F0E75F03584632D720CB6BD"),
            new(79, "HP flask inventory category getter", 0x66bd60, 51, "7FB9A6EC4F6FBB8679005477A821309E3D926EB86755293A7C32445190B26003"),
            new(80, "embedded inventory construction", 0x1ef635, 38, "FF08DDE236D7ED49259B9CDC1224ECDBC131BAF9F3F21699C57E848CB56FA8FA"),
            new(81, "equipped items inventory link", 0x1f709f, 7, "753A62C929CAA6D9DDEE5668E231718F53CBF37BE08C8899964F0411A02C8F7D"),
            new(82, "HP flask goods assigned to the reserved slot", 0x204ed9, 301, "2F11B85A1CC0093DBCE926FE99192ED85FE87CED690377131D73F5CB6A11F1AD"),
            new(83, "equipped items store inventory handle and index", 0x1f7846, 56, "8297996F619336832CBF4D0BEB3D92E3AFD2848C83A9B68D3A6E17F8150FB4B1"),
            new(84, "equipped items read inventory index", 0x1f74a0, 34, "C0ADA2579C51E11EEE1E08C7EB8373B2016F6D846751B992C3392A4861ED8192"),
            new(85, "inventory bounds and partition selection", 0x1f6d80, 90, "00B5695B79FE6DF5004F43EF74EF1DA36F363FF1B5DA17C77EF842854046E47B"),
            new(86, "inventory entry goods and quantity accessors", 0x754030, 20, "4B79B1F0B371B9E3AA2CDCDE5CA640A3C0C882B8CEB03E71616426F0573375F9"),
            new(87, "item display reads inventory quantity", 0x8b9c94, 56, "2430644D0845AF8D9677EFE3DFDFFE8B0F4921B6158F08591207A6AFA6B15592"),
            new(88, "inventory array count initialization", 0x14d49c6, 120, "7D5C63C3367C78DDC72BF6C47216CF3193FFDEF6FE02FAFD16203ED2343A5B73"),
            new(89, "inventory partition pointer initialization", 0x754616, 37, "25BE0BAE585479E3869CEE270355DED89B26EF1492D08CA9356364235F6F75E6"),
            new(99, "HKS flask dispatch table", 0x3fb26c, 107, "8EFD81B6CD5F8F324963EC3402B566EBB947EA4F56ABA86471A3492244E7EEAE"),
        ], [FlaskSlot.InventoryType, PlayerPredicate]);

    private static readonly TraceDefinition<uint> BoltTrace = new(0x124,
        [
            new(90, "HKS bolt loading dispatch index", 0x3fb147, 1, "A83DD0CCBFFE39D071CC317DDF6E97F5C6B1C87AF91919271F9FA140B0508C6C"),
            new(91, "HKS bolt loading branch", 0x3f917c, 80, "E489AAC905DE354ED53D8F8A99526273447E76DB23E2368A42504DA6F95FE44A"),
            new(92, "selected weapon bolt byte reader", 0x381ac0, 43, "55D5221CA08AB1AAEAB804B7F22B224C415F11C9AAA9369132EF3F5BBEA44CB1"),
            new(93, "selected weapon bolt byte writer", 0x3822d0, 38, "CAAD101FA113126E56EAE756D64F1886221EC72CB086A7839A50B8BA76B2FA7C"),
            new(94, "local player predicate", 0x4d2f00, 3, "E18AACCE29AFFCDDDAA5F641AC1EC12552E0FE9D066E6408941B1792818B8619"),
            new(100, "HKS bolt loading dispatch target", 0x3faf14, 4, "3EA5AE148B491975715A70EB2B5F87651F42D019FDEEF78F7CC02801BAE79A25"),
        ], [PlayerPredicate]);

    private static readonly TraceDefinition<ModuleProbeLayout> AnimationEndTrace = new(ActionLayout.Flags,
        [
            new(95, "HKS animation end branch", 0x3f91cc, 42, "E93CBEACD47BAB5056A62603FC0696F918BB1E9847D5026F3C1840611AF1BE9D"),
            new(96, "animation end flag reader", 0x3e8030, 17, "0AD601667021CA0331E9DADD4940F6B932A2D91D97A91882A7112FF916A954A3"),
            new(97, "animation end flag setter", 0x3e8240, 22, "8449D7E13FC7505165058AFBF2989B600F1AC57E6DBA67D4F9C654C8DD9E91D9"),
            new(98, "animation end flag initializer", 0x3e740c, 7, "70FF03845BF45123DF7E5C739BAF44644F5872440FD9B80F7D86808F67252EC7"),
            new(101, "HKS animation end dispatch index", 0x3fb148, 1, "6DA43B944E494E885E69AF021F93C6D9331C78AA228084711429160A5BBD15B5"),
            new(102, "HKS animation end dispatch target", 0x3faf18, 4, "2DFCE3BB003C35CCECF337C8B0E0E9AA801ACF23E64E8F78BC5F9E8C63AA6576"),
        ], [ActionLayout.Flags.Type]);

    private static readonly TraceDefinition<ActionTraceLayout> CompanionActions = ActionTrace with
    {
        Layout = ActionLayout with { ExtendedRequests = true, Magic = Modules.Magic, SwordArts = Modules.SwordArts, Skill = Modules.Skill },
        Tables = [.. ActionTrace.Tables, Modules.Magic.Type, Modules.SwordArts.Type, Modules.Skill.Type, HeroTable],
        Anchors = [.. ActionTrace.Anchors, .. LogActionTrace.Anchors.Where(a => a.Index is >= 108 and <= 116 or >= 121 and <= 125 or >= 130 and <= 149)]
    };

    public static BuildProfile CompanionTrace => MenuTrace with
    {
        WeaponTrace = WeaponTrace, ActionTrace = CompanionActions, FlaskTrace = FlaskTrace,
        BoltTrace = BoltTrace, AnimationEndTrace = AnimationEndTrace
    };

    public static BuildProfile TelemetryTrace(bool weaponClasses, bool actionCandidates) => Supported with
    {
        WeaponTrace = weaponClasses ? LogWeaponTrace : null,
        ActionTrace = actionCandidates ? LogActionTrace : null,
        FlaskTrace = actionCandidates ? FlaskTrace : null,
        BoltTrace = actionCandidates ? BoltTrace : null,
        AnimationEndTrace = actionCandidates ? AnimationEndTrace : null,
    };

}
