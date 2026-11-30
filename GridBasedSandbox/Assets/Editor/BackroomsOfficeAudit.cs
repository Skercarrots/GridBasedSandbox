using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsOfficeAudit — Multi-seed architectural, density-distribution, and
//  prop-placement audit for Zone_OfficeCubicles & Zone_StandardLobby, plus a
//  crisp 384×384 (4×4 suites = 64×64 blocks) top-down floor-plan visualizer
//  saved to Logs/MicroVoxel/previews/.
//
//  Menu: GridBasedSandbox > Backrooms > Audit Office Cubicle Layout & Spawns
//  CLI:  -executeMethod BackroomsOfficeAudit.RunHeadless
// ─────────────────────────────────────────────────────────────────────────────

public static class BackroomsOfficeAudit
{
    private const string AuditMapPath = "Logs/MicroVoxel/previews/Backrooms_OfficeCubicles_LayoutMap.png";
    private const string AuditTxtPath = "Logs/MicroVoxel/backrooms_office_audit.txt";

    [MenuItem("GridBasedSandbox/Backrooms/Audit Office Cubicle Layout & Spawns")]
    public static void RunFromMenu()
    {
        bool ok = RunAudit(out string report);
        if (ok) Debug.Log(report);
        else Debug.LogError(report);
    }

    public static void RunHeadless()
    {
        bool ok = RunAudit(out string report);
        Debug.Log(report);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool RunAudit(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== BACKROOMS OFFICE SUITE MULTI-SEED LAYOUT, DENSITY & RARE PROPS AUDIT ===");

        var gen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var settings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        var officeZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_OfficeCubicles.asset");
        var lobbyZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_StandardLobby.asset");

        if (gen == null || settings == null || officeZone == null || lobbyZone == null)
        {
            report = "FAIL: Required Backrooms assets could not be loaded.";
            return false;
        }

        settings.blockRegistry.Initialize();
        gen.Prepare();

        byte metalPanelId    = FindBlockId("Backrooms_MetalPanel");
        byte dividerId       = FindBlockId("Backrooms_CubicleDivider");
        byte deskLeftId      = FindBlockId("Backrooms_OfficeDesk_x0_y0_z0");
        byte deskRightId     = FindBlockId("Backrooms_OfficeDesk_x1_y0_z0");
        byte chairId         = FindBlockId("Backrooms_OfficeChair");
        byte pcId            = FindBlockId("Backrooms_RetroPC");
        byte lampId          = FindBlockId("Backrooms_DeskLamp");
        byte paperId         = FindBlockId("Backrooms_PaperStackAndTray");
        byte cabinetId       = FindBlockId("Backrooms_FilingCabinet");
        byte plantId         = FindBlockId("Backrooms_PottedOfficePlant");
        byte coolerId        = FindBlockId("Backrooms_WaterCooler");
        byte exitSignId      = FindBlockId("Backrooms_ExitSign");

        byte chalkNotesL     = FindBlockId("Backrooms_ChalkboardNotes_x0_y0_z0");
        byte chalkNotesR     = FindBlockId("Backrooms_ChalkboardNotes_x1_y0_z0");
        byte chalkFranticL   = FindBlockId("Backrooms_ChalkboardFrantic_x0_y0_z0");
        byte chalkFranticR   = FindBlockId("Backrooms_ChalkboardFrantic_x1_y0_z0");
        byte corkL           = FindBlockId("Backrooms_CorkboardPostIts_x0_y0_z0");
        byte corkR           = FindBlockId("Backrooms_CorkboardPostIts_x1_y0_z0");
        byte wallPostItsId   = FindBlockId("Backrooms_WallPostIts");
        byte floorPapersId   = FindBlockId("Backrooms_ScatteredPapers");
        byte singlePaperId   = FindBlockId("Backrooms_SinglePaperSheet");
        byte twoPapersId     = FindBlockId("Backrooms_TwoLoosePapers");
        byte crumpledPaperId = FindBlockId("Backrooms_CrumpledPapers");
        byte binderStackId   = FindBlockId("Backrooms_DroppedBinderStack");

        int yCarpet   = settings.WorldYToLocal(1);
        int yFirstAir = settings.WorldYToLocal(2);
        int yUpper    = settings.WorldYToLocal(3);
        int yLastAir  = settings.WorldYToLocal(1 + gen.FreeHeight);
        int w         = settings.chunkWidth;

        int[] seeds = { 12345, 22222, 555123, 77777, 98765 };

        int officeChunksAudited = 0;
        int metalPanelsInOffice = 0;
        int dividers = 0, deskLefts = 0, deskRights = 0, brokenDesks = 0;
        int chairs = 0, pcs = 0, lamps = 0, papers = 0, cabinets = 0, plants = 0, coolers = 0, exitSigns = 0;
        int chalkNotes = 0, chalkFrantic = 0, corkboards = 0, wallPostIts = 0;
        int scatteredPapers = 0, singlePapers = 0, twoPapers = 0, crumpledPapers = 0, binderStacks = 0;
        int brokenBoards = 0, floatingBoards = 0, obstructedBoards = 0, floatingWallPostIts = 0;
        int floatingClutter = 0, misalignedPcs = 0, invalidFloorProps = 0, invalidCabinetBacks = 0;
        int[] deskRotCounts = new int[4];
        int desksEmpty = 0, desksWithPc = 0, desksWithLamp = 0, desksWithPaper = 0;

        // Per-suite density distribution metrics (1 chunk == 1 exact 16x16 office suite!)
        int emptySuites = 0, minimalSuites = 0, moderateSuites = 0, denseSuites = 0;
        int minPropsPerSuite = int.MaxValue, maxPropsPerSuite = 0;

        int lobbyChunksAudited = 0;
        int lobbyPlants = 0, lobbyDesks = 0, lobbyBrokenDesks = 0, lobbyCoolers = 0, lobbyChairs = 0, lobbyPapers = 0;

        // 1. Audit real BackroomsGenerator chunks belonging to Zone_OfficeCubicles & Zone_StandardLobby across 5 seeds
        foreach (int seed in seeds)
        {
            var officeChunkCoords = new HashSet<Vector2Int>();
            var lobbyChunkCoords  = new HashSet<Vector2Int>();

            for (int cx = -20; cx <= 20; cx++)
            for (int cz = -20; cz <= 20; cz++)
            {
                int sampleWx = cx * w + 8;
                int sampleWz = cz * w + 8;
                var z = gen.GetZoneAt(sampleWx, sampleWz, seed);
                if (z == officeZone && officeChunkCoords.Count < 24)
                {
                    if (gen.GetZoneAt(cx * w, cz * w, seed) == officeZone &&
                        gen.GetZoneAt(cx * w + 15, cz * w + 15, seed) == officeZone &&
                        gen.GetZoneAt(cx * w, cz * w + 15, seed) == officeZone &&
                        gen.GetZoneAt(cx * w + 15, cz * w, seed) == officeZone)
                    {
                        officeChunkCoords.Add(new Vector2Int(cx, cz));
                    }
                }
                else if (z == lobbyZone && lobbyChunkCoords.Count < 16)
                {
                    lobbyChunkCoords.Add(new Vector2Int(cx, cz));
                }
            }

            var cache = new Dictionary<Vector2Int, VoxelChunkData>();
            VoxelChunkData GetChunk(Vector2Int cc)
            {
                if (!cache.TryGetValue(cc, out var d))
                {
                    d = new VoxelChunkData(cc, w, settings.TotalWorldHeight);
                    gen.Generate(d, settings, seed);
                    cache[cc] = d;
                }
                return d;
            }

            byte GetBlk(int wx, int ly, int wz)
            {
                var cc = new Vector2Int(FloorDiv(wx, w), FloorDiv(wz, w));
                var d = GetChunk(cc);
                return d.GetBlock(wx - d.WorldOriginX, ly, wz - d.WorldOriginZ);
            }

            byte GetRot(int wx, int ly, int wz)
            {
                var cc = new Vector2Int(FloorDiv(wx, w), FloorDiv(wz, w));
                var d = GetChunk(cc);
                return d.GetBlockRotation(wx - d.WorldOriginX, ly, wz - d.WorldOriginZ);
            }

            void VerifyWallBoardHalf(int wx, int wz, byte b0, byte rot, byte expectedPartnerId, bool isLeft, string label)
            {
                if (b0 != 0) obstructedBoards++;

                BackXZ(rot, out int bdx, out int bdz);
                byte backBlk = GetBlk(wx + bdx, yUpper, wz + bdz);
                if (backBlk == 0)
                {
                    floatingBoards++;
                    sb.AppendLine($"  [DIAG] FloatingBoard ({label}) seed={seed} ({wx},{wz}) rot={rot} back=({wx+bdx},{wz+bdz}) blk=0");
                }

                Vector3Int off = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), rot);
                int px = isLeft ? wx + off.x : wx - off.x;
                int pz = isLeft ? wz + off.z : wz - off.z;
                byte pBlk = GetBlk(px, yUpper, pz);
                byte pRot = GetRot(px, yUpper, pz);
                if (pBlk != expectedPartnerId || pRot != rot)
                {
                    brokenBoards++;
                    sb.AppendLine($"  [DIAG] BrokenBoard ({label}) seed={seed} ({wx},{wz}) rot={rot} -> partner ({px},{pz}) blk={pBlk} rot={pRot}");
                }
            }

            foreach (var cc in officeChunkCoords)
            {
                var d = GetChunk(cc);
                officeChunksAudited++;

                int suitePropCount = 0;
                bool touchedBySpecialRoom = false;

                for (int lx = 0; lx < w; lx++)
                for (int lz = 0; lz < w; lz++)
                {
                    int wx = d.WorldOriginX + lx;
                    int wz = d.WorldOriginZ + lz;
                    if (gen.GetZoneAt(wx, wz, seed) != officeZone) continue;

                    var cell = gen.EvaluateCell(wx, wz, seed, includeSpecialRooms: true);
                    if (cell.isSpecialRoom || cell.isArrivalRoom)
                    {
                        touchedBySpecialRoom = true;
                        continue;
                    }

                    byte bFloor = d.GetBlock(lx, yCarpet, lz);
                    byte b0     = d.GetBlock(lx, yFirstAir, lz);
                    byte r0     = d.GetBlockRotation(lx, yFirstAir, lz);
                    byte b1     = d.GetBlock(lx, yUpper, lz);
                    byte r1     = d.GetBlockRotation(lx, yUpper, lz);
                    byte bTop   = d.GetBlock(lx, yLastAir, lz);

                    if (b0 == metalPanelId || b1 == metalPanelId)
                        metalPanelsInOffice++;

                    if (b0 == dividerId) { dividers++; suitePropCount++; }
                    else if (b0 == chairId)
                    {
                        chairs++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == cabinetId)
                    {
                        cabinets++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                        BackXZ(r0, out int bx, out int bz);
                        byte backBlk = GetBlk(wx + bx, yFirstAir, wz + bz);
                        if (backBlk == 0) invalidCabinetBacks++;
                    }
                    else if (b0 == plantId) { plants++; suitePropCount++; if (bFloor == 0) invalidFloorProps++; }
                    else if (b0 == coolerId) { coolers++; suitePropCount++; if (bFloor == 0) invalidFloorProps++; }
                    else if (b0 == floorPapersId)
                    {
                        scatteredPapers++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == singlePaperId)
                    {
                        singlePapers++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == twoPapersId)
                    {
                        twoPapers++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == crumpledPaperId)
                    {
                        crumpledPapers++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == binderStackId)
                    {
                        binderStacks++;
                        suitePropCount++;
                        if (bFloor == 0) invalidFloorProps++;
                    }
                    else if (b0 == deskLeftId)
                    {
                        deskLefts++;
                        suitePropCount++;
                        deskRotCounts[r0 & 3]++;
                        if (bFloor == 0) invalidFloorProps++;

                        Vector3Int secOff = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), r0);
                        int sx = wx + secOff.x, sz = wz + secOff.z;
                        byte secBlk = GetBlk(sx, yFirstAir, sz);
                        byte secRot = GetRot(sx, yFirstAir, sz);
                        if (secBlk != deskRightId || secRot != r0)
                        {
                            var secCell = gen.EvaluateCell(sx, sz, seed, includeSpecialRooms: true);
                            sb.AppendLine($"  [DIAG] BrokenDeskL seed={seed} ({wx},{wz}) rot={r0} -> sec ({sx},{sz}) blk={secBlk} rot={secRot} secSpecial={secCell.isSpecialRoom} secZone={secCell.zone?.zoneName}");
                            brokenDesks++;
                        }
                        else
                        {
                            byte secUp = GetBlk(sx, yUpper, sz);
                            bool hasPc    = (b1 == pcId || secUp == pcId);
                            bool hasLamp  = (b1 == lampId || secUp == lampId);
                            bool hasPaper = (b1 == paperId || secUp == paperId);
                            if (hasPc) desksWithPc++;
                            if (hasLamp) desksWithLamp++;
                            if (hasPaper) desksWithPaper++;
                            if (!hasPc && !hasLamp && !hasPaper) desksEmpty++;
                        }
                    }
                    else if (b0 == deskRightId)
                    {
                        deskRights++;
                        suitePropCount++;
                        Vector3Int origOff = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), r0);
                        byte origBlk = GetBlk(wx - origOff.x, yFirstAir, wz - origOff.z);
                        byte origRot = GetRot(wx - origOff.x, yFirstAir, wz - origOff.z);
                        if (origBlk != deskLeftId || origRot != r0)
                        {
                            var origCell = gen.EvaluateCell(wx - origOff.x, wz - origOff.z, seed, includeSpecialRooms: true);
                            sb.AppendLine($"  [DIAG] BrokenDeskR seed={seed} ({wx},{wz}) rot={r0} -> orig ({wx - origOff.x},{wz - origOff.z}) blk={origBlk} rot={origRot} origSpecial={origCell.isSpecialRoom} origZone={origCell.zone?.zoneName}");
                            brokenDesks++;
                        }
                    }

                    // Upper-layer desktop clutter audit: must rest strictly on an OfficeDesk sub-block!
                    if (b1 == pcId || b1 == lampId || b1 == paperId)
                    {
                        if (b1 == pcId) pcs++;
                        else if (b1 == lampId) lamps++;
                        else papers++;

                        if (b0 != deskLeftId && b0 != deskRightId)
                            floatingClutter++;
                        if (b1 == pcId && r1 != r0)
                            misalignedPcs++;
                    }
                    // Eye-level wall-mounted 2x1x1 boards (ChalkboardNotes, ChalkboardFrantic, CorkboardPostIts)
                    else if (b1 == chalkNotesL)
                    {
                        chalkNotes++;
                        suitePropCount++;
                        VerifyWallBoardHalf(wx, wz, b0, r1, chalkNotesR, isLeft: true, "ChalkNotesL");
                    }
                    else if (b1 == chalkNotesR)
                    {
                        VerifyWallBoardHalf(wx, wz, b0, r1, chalkNotesL, isLeft: false, "ChalkNotesR");
                    }
                    else if (b1 == chalkFranticL)
                    {
                        chalkFrantic++;
                        suitePropCount++;
                        VerifyWallBoardHalf(wx, wz, b0, r1, chalkFranticR, isLeft: true, "ChalkFranticL");
                    }
                    else if (b1 == chalkFranticR)
                    {
                        VerifyWallBoardHalf(wx, wz, b0, r1, chalkFranticL, isLeft: false, "ChalkFranticR");
                    }
                    else if (b1 == corkL)
                    {
                        corkboards++;
                        suitePropCount++;
                        VerifyWallBoardHalf(wx, wz, b0, r1, corkR, isLeft: true, "CorkboardL");
                    }
                    else if (b1 == corkR)
                    {
                        VerifyWallBoardHalf(wx, wz, b0, r1, corkL, isLeft: false, "CorkboardR");
                    }
                    else if (b1 == wallPostItsId)
                    {
                        wallPostIts++;
                        suitePropCount++;
                        BackXZ(r1, out int bdx, out int bdz);
                        if (GetBlk(wx + bdx, yUpper, wz + bdz) == 0)
                        {
                            floatingWallPostIts++;
                            sb.AppendLine($"  [DIAG] FloatingWallPostIt seed={seed} ({wx},{wz}) rot={r1}");
                        }
                    }

                    if (bTop == exitSignId) exitSigns++;
                }

                if (!touchedBySpecialRoom)
                {
                    if (suitePropCount < minPropsPerSuite) minPropsPerSuite = suitePropCount;
                    if (suitePropCount > maxPropsPerSuite) maxPropsPerSuite = suitePropCount;
                    if (suitePropCount == 0)       emptySuites++;
                    else if (suitePropCount <= 6)  minimalSuites++;
                    else if (suitePropCount <= 16) moderateSuites++;
                    else                           denseSuites++;
                }
            }

            foreach (var cc in lobbyChunkCoords)
            {
                var d = GetChunk(cc);
                lobbyChunksAudited++;
                for (int lx = 0; lx < w; lx++)
                for (int lz = 0; lz < w; lz++)
                {
                    int wx = d.WorldOriginX + lx;
                    int wz = d.WorldOriginZ + lz;
                    if (gen.GetZoneAt(wx, wz, seed) != lobbyZone) continue;

                    byte b0 = d.GetBlock(lx, yFirstAir, lz);
                    byte r0 = d.GetBlockRotation(lx, yFirstAir, lz);
                    if (b0 == plantId) lobbyPlants++;
                    else if (b0 == coolerId) lobbyCoolers++;
                    else if (b0 == chairId) lobbyChairs++;
                    else if (b0 == floorPapersId || b0 == singlePaperId || b0 == twoPapersId || b0 == crumpledPaperId || b0 == binderStackId)
                        lobbyPapers++;
                    else if (b0 == deskLeftId)
                    {
                        lobbyDesks++;
                        Vector3Int secOff = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), r0);
                        if (GetBlk(wx + secOff.x, yFirstAir, wz + secOff.z) != deskRightId ||
                            GetRot(wx + secOff.x, yFirstAir, wz + secOff.z) != r0)
                            lobbyBrokenDesks++;
                    }
                }
            }
        }

        // 2. Render crisp 4x4 Office Suites (64x64 blocks = 384x384 PNG) top-down floor plan for visual QA
        RenderOfficeLayoutMap(gen, settings, officeZone, 12345,
            dividerId, deskLeftId, deskRightId, chairId, pcId, lampId, paperId, cabinetId, plantId, coolerId, metalPanelId,
            chalkNotesL, chalkNotesR, chalkFranticL, chalkFranticR, corkL, corkR, wallPostItsId,
            floorPapersId, singlePaperId, twoPapersId, crumpledPaperId, binderStackId);

        int distinctDeskRots = 0;
        for (int i = 0; i < 4; i++) if (deskRotCounts[i] > 0) distinctDeskRots++;

        bool zeroMetalPanels = metalPanelsInOffice == 0;
        bool desksHealthy    = deskLefts > 0 && brokenDesks == 0 && lobbyBrokenDesks == 0;
        bool clutterHealthy  = floatingClutter == 0 && misalignedPcs == 0 && invalidFloorProps == 0 && invalidCabinetBacks == 0;
        bool papersHealthy   = scatteredPapers > 0 && singlePapers > 0 && twoPapers > 0 && crumpledPapers > 0 && binderStacks > 0;
        bool boardsHealthy   = brokenBoards == 0 && floatingBoards == 0 && obstructedBoards == 0 && floatingWallPostIts == 0 &&
                               chalkNotes > 0 && chalkFrantic > 0 && corkboards > 0 && wallPostIts > 0 && papersHealthy;
        bool densityHealthy  = emptySuites > 0 && minimalSuites > 0 && moderateSuites > 0 && denseSuites > 0 && minPropsPerSuite == 0;
        bool varietyHealthy  = dividers > 0 && chairs > 0 && pcs > 0 && lamps > 0 && papers > 0 &&
                               cabinets > 0 && plants > 0 && distinctDeskRots == 4 &&
                               desksEmpty > 0 && desksWithPc > 0 && desksWithLamp > 0 && desksWithPaper > 0;
        bool lobbyHealthy    = lobbyChunksAudited > 0 && lobbyPlants > 0;

        sb.AppendLine($"Office chunks audited (5 seeds): {officeChunksAudited}");
        sb.AppendLine($"  Backrooms_MetalPanel count:    {metalPanelsInOffice} (expected 0)");
        sb.AppendLine($"  Suite Density Distribution:    Empty(0)={emptySuites}, Minimal(1-6)={minimalSuites}, Moderate(7-16)={moderateSuites}, Dense(17+)={denseSuites} [min={minPropsPerSuite}, max={maxPropsPerSuite}]");
        sb.AppendLine($"  Cubicle Dividers:              {dividers}");
        sb.AppendLine($"  2m Office Desks (L/R pairs):   {deskLefts} complete, {brokenDesks} broken, rotDist=[{deskRotCounts[0]},{deskRotCounts[1]},{deskRotCounts[2]},{deskRotCounts[3]}]");
        sb.AppendLine($"  Desk Clutter Variety:          PC={desksWithPc}, Lamp={desksWithLamp}, Paper={desksWithPaper}, Empty={desksEmpty}");
        sb.AppendLine($"  Standard Props Spawned:        Chairs={chairs}, RetroPC={pcs}, DeskLamp={lamps}, PaperTray={papers}, Cabinets={cabinets}, Plants={plants}, Coolers={coolers}, ExitSigns={exitSigns}");
        sb.AppendLine($"  Rare Wall Story Props:         ChalkNotes={chalkNotes}, ChalkFrantic={chalkFrantic}, Corkboards={corkboards}, WallPostIts={wallPostIts}");
        sb.AppendLine($"  Floor Paper Variations (5):    SingleSheet={singlePapers}, TwoLoose={twoPapers}, Crumpled={crumpledPapers}, ScatteredFolder={scatteredPapers}, DroppedBinder={binderStacks}");
        sb.AppendLine($"  Integrity Checks:              floatingClutter={floatingClutter}, misalignedPC={misalignedPcs}, invalidFloor={invalidFloorProps}, floatingCabinets={invalidCabinetBacks}, brokenBoards={brokenBoards}, floatingBoards={floatingBoards}, obstructedBoards={obstructedBoards}, floatingPostIts={floatingWallPostIts}");
        sb.AppendLine($"Lobby chunks audited (5 seeds):  {lobbyChunksAudited} (Plants={lobbyPlants}, Desks={lobbyDesks} [broken={lobbyBrokenDesks}], Coolers={lobbyCoolers}, Chairs={lobbyChairs}, ScatteredPapers={lobbyPapers})");
        sb.AppendLine($"Layout visual map saved:         {AuditMapPath}");

        bool pass = zeroMetalPanels && desksHealthy && clutterHealthy && boardsHealthy && densityHealthy && varietyHealthy && lobbyHealthy;
        sb.AppendLine(pass
            ? "OVERALL OFFICE AUDIT: PASSED (100% GREEN)"
            : $"OVERALL OFFICE AUDIT: FAILED (zeroMetal={zeroMetalPanels}, desks={desksHealthy}, clutter={clutterHealthy}, boards={boardsHealthy}, density={densityHealthy}, variety={varietyHealthy}, lobby={lobbyHealthy})");

        report = sb.ToString();
        string dir = Path.GetDirectoryName(AuditTxtPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(AuditTxtPath, report, Encoding.UTF8);
        return pass;
    }

    private static void RenderOfficeLayoutMap(
        BackroomsGenerator baseGen,
        VoxelWorldSettings settings,
        BackroomsZoneProfile officeZone,
        int seed,
        byte dividerId, byte deskLeftId, byte deskRightId, byte chairId,
        byte pcId, byte lampId, byte paperId, byte cabinetId, byte plantId, byte coolerId, byte metalPanelId,
        byte chalkNotesL, byte chalkNotesR, byte chalkFranticL, byte chalkFranticR,
        byte corkL, byte corkR, byte wallPostItsId,
        byte floorPapersId, byte singlePaperId, byte twoPapersId, byte crumpledPaperId, byte binderStackId)
    {
        // Generate a clean 4x4 grid of 16x16 office suites (64x64 blocks) using a temporary clone locked to Zone_OfficeCubicles
        var tempGen = UnityEngine.Object.Instantiate(baseGen);
        var so = new SerializedObject(tempGen);
        var zProp = so.FindProperty("zones");
        zProp.ClearArray();
        zProp.InsertArrayElementAtIndex(0);
        zProp.GetArrayElementAtIndex(0).objectReferenceValue = officeZone;
        so.FindProperty("continents").ClearArray();
        so.FindProperty("specialRooms").ClearArray();
        so.ApplyModifiedPropertiesWithoutUndo();
        tempGen.Prepare();

        const int chunks = 4; // 4x4 suites = 64x64 blocks (chunks 1..4 so arrival room at 0,0 doesn't overlap)
        const int blocks = chunks * 16;
        const int scale  = 6; // 6x6 px per block => 384x384 PNG
        int imgW = blocks * scale;
        int imgH = blocks * scale;

        var pixels = new Color32[imgW * imgH];
        int yFirstAir = settings.WorldYToLocal(2);
        int yUpper    = settings.WorldYToLocal(3);

        Color32 colFloor        = new Color32(198, 186, 134, 255);
        Color32 colWall         = new Color32(105, 96, 62, 255);
        Color32 colDoor         = new Color32(215, 204, 152, 255);
        Color32 colDivider      = new Color32(92, 96, 104, 255);
        Color32 colDivFab       = new Color32(152, 144, 120, 255);
        Color32 colDesk         = new Color32(182, 148, 102, 255);
        Color32 colDeskEdge     = new Color32(118, 94, 62, 255);
        Color32 colChair        = new Color32(110, 98, 72, 255);
        Color32 colCabinet      = new Color32(124, 120, 104, 255);
        Color32 colPlant        = new Color32(72, 118, 66, 255);
        Color32 colCooler       = new Color32(110, 186, 218, 255);
        Color32 colPc           = new Color32(74, 246, 38, 255);
        Color32 colLamp         = new Color32(255, 236, 150, 255);
        Color32 colPaper        = new Color32(246, 240, 220, 255);
        Color32 colChalkNotes   = new Color32(36, 102, 76, 255);   // Teal-green chalkboard
        Color32 colChalkFrantic = new Color32(178, 42, 42, 255);   // Red-marked frantic chalkboard
        Color32 colCorkboard    = new Color32(214, 150, 74, 255);  // Warm tan corkboard
        Color32 colWallPostIt   = new Color32(255, 224, 64, 255);  // Bright post-it note on wall
        Color32 colFloorPaper   = new Color32(244, 238, 214, 255); // Scattered floor papers
        Color32 colErrorRed     = new Color32(255, 0, 255, 255);   // Should never appear (MetalPanel!)

        void FillRect(int x0, int y0, int rw, int rh, Color32 c)
        {
            for (int py = y0; py < y0 + rh; py++)
            {
                if ((uint)py >= (uint)imgH) continue;
                int row = py * imgW;
                for (int px = x0; px < x0 + rw; px++)
                {
                    if ((uint)px >= (uint)imgW) continue;
                    pixels[row + px] = c;
                }
            }
        }

        for (int cx = 0; cx < chunks; cx++)
        for (int cz = 0; cz < chunks; cz++)
        {
            var data = new VoxelChunkData(new Vector2Int(cx + 1, cz + 1), 16, settings.TotalWorldHeight);
            tempGen.Generate(data, settings, seed);

            for (int lx = 0; lx < 16; lx++)
            for (int lz = 0; lz < 16; lz++)
            {
                int bx = cx * 16 + lx;
                int bz = cz * 16 + lz;
                int px0 = bx * scale;
                int py0 = bz * scale;

                byte b0 = data.GetBlock(lx, yFirstAir, lz);
                byte r0 = data.GetBlockRotation(lx, yFirstAir, lz);
                byte b1 = data.GetBlock(lx, yUpper, lz);
                byte r1 = data.GetBlockRotation(lx, yUpper, lz);
                var cell = tempGen.EvaluateCell(data.WorldOriginX + lx, data.WorldOriginZ + lz, seed);

                FillRect(px0, py0, scale, scale, cell.isDoorway ? colDoor : colFloor);

                if (b0 == metalPanelId)
                {
                    FillRect(px0, py0, scale, scale, colErrorRed);
                }
                else if (cell.isSolidWall)
                {
                    FillRect(px0, py0, scale, scale, colWall);
                }
                else if (b0 == dividerId)
                {
                    if ((r0 & 1) == 0)
                    {
                        FillRect(px0, py0 + 2, scale, 2, colDivFab);
                        FillRect(px0, py0 + 1, scale, 1, colDivider);
                        FillRect(px0, py0 + 4, scale, 1, colDivider);
                    }
                    else
                    {
                        FillRect(px0 + 2, py0, 2, scale, colDivFab);
                        FillRect(px0 + 1, py0, 1, scale, colDivider);
                        FillRect(px0 + 4, py0, 1, scale, colDivider);
                    }
                }
                else if (b0 == deskLeftId || b0 == deskRightId)
                {
                    FillRect(px0, py0, scale, scale, colDeskEdge);
                    FillRect(px0 + 1, py0 + 1, scale - 2, scale - 2, colDesk);
                    if (b1 == pcId)
                        FillRect(px0 + 2, py0 + 2, 2, 2, colPc);
                    else if (b1 == lampId)
                        FillRect(px0 + 2, py0 + 2, 2, 2, colLamp);
                    else if (b1 == paperId)
                        FillRect(px0 + 2, py0 + 2, 2, 2, colPaper);
                }
                else if (b0 == chairId)
                {
                    FillRect(px0 + 1, py0 + 1, 4, 4, colChair);
                }
                else if (b0 == cabinetId)
                {
                    FillRect(px0 + 1, py0 + 1, 4, 4, colCabinet);
                }
                else if (b0 == plantId)
                {
                    FillRect(px0 + 1, py0 + 1, 4, 4, colPlant);
                }
                else if (b0 == coolerId)
                {
                    FillRect(px0 + 1, py0 + 1, 4, 4, colCooler);
                }
                else if (b0 == floorPapersId)
                {
                    FillRect(px0 + 1, py0 + 1, 2, 2, colFloorPaper);
                    FillRect(px0 + 3, py0 + 3, 2, 2, colFloorPaper);
                    FillRect(px0 + 4, py0 + 1, 1, 1, colWallPostIt);
                }
                else if (b0 == singlePaperId)
                {
                    FillRect(px0 + 2, py0 + 2, 2, 3, colFloorPaper);
                }
                else if (b0 == twoPapersId)
                {
                    FillRect(px0 + 1, py0 + 1, 2, 2, colFloorPaper);
                    FillRect(px0 + 3, py0 + 2, 2, 2, colFloorPaper);
                }
                else if (b0 == crumpledPaperId)
                {
                    FillRect(px0 + 1, py0 + 2, 2, 2, colFloorPaper);
                    FillRect(px0 + 4, py0 + 4, 1, 1, colFloorPaper);
                }
                else if (b0 == binderStackId)
                {
                    FillRect(px0 + 1, py0 + 3, 2, 2, new Color32(69, 86, 102, 255));
                    FillRect(px0 + 3, py0 + 1, 2, 2, colFloorPaper);
                }

                // Draw eye-level wall-mounted props hugging their backing wall edge!
                if (b1 == chalkNotesL || b1 == chalkNotesR ||
                    b1 == chalkFranticL || b1 == chalkFranticR ||
                    b1 == corkL || b1 == corkR || b1 == wallPostItsId)
                {
                    Color32 c = (b1 == chalkNotesL || b1 == chalkNotesR) ? colChalkNotes
                              : (b1 == chalkFranticL || b1 == chalkFranticR) ? colChalkFrantic
                              : (b1 == corkL || b1 == corkR) ? colCorkboard
                              : colWallPostIt;

                    int thick = (b1 == wallPostItsId) ? 2 : 3;
                    switch (r1 & 3)
                    {
                        case 0: FillRect(px0, py0, scale, thick, c); break;                // Against South wall (-Z)
                        case 1: FillRect(px0, py0, thick, scale, c); break;                // Against West wall (-X)
                        case 2: FillRect(px0, py0 + scale - thick, scale, thick, c); break;// Against North wall (+Z)
                        default: FillRect(px0 + scale - thick, py0, thick, scale, c); break;
                    }
                }
            }
        }

        UnityEngine.Object.DestroyImmediate(tempGen);

        var raw = new byte[pixels.Length * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            raw[i * 4 + 0] = pixels[i].r;
            raw[i * 4 + 1] = pixels[i].g;
            raw[i * 4 + 2] = pixels[i].b;
            raw[i * 4 + 3] = 255;
        }

        byte[] png = ImageConversion.EncodeArrayToPNG(raw, GraphicsFormat.R8G8B8A8_SRGB, (uint)imgW, (uint)imgH);
        string dir = Path.GetDirectoryName(AuditMapPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(AuditMapPath, png);
    }

    private static byte FindBlockId(string fileStem)
    {
        var bt = AssetDatabase.LoadAssetAtPath<VoxelBlockType>($"Assets/ScriptableObjects/Voxel World/Blocks/{fileStem}.asset");
        return bt != null ? bt.blockId : (byte)0;
    }

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : (a - b + 1) / b;

    private static void BackXZ(byte rotY, out int bx, out int bz)
    {
        switch (rotY & 3)
        {
            case 1: bx = -1; bz = 0;  break; // facing +X -> wall at -X
            case 2: bx = 0;  bz = 1;  break; // facing -Z -> wall at +Z
            case 3: bx = 1;  bz = 0;  break; // facing -X -> wall at +X
            default: bx = 0; bz = -1; break; // facing +Z -> wall at -Z
        }
    }
}
