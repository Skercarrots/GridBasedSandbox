using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  OfficeCubicleLayout — Authentic late-90s / early-2000s Backrooms corporate
//  office suites with guaranteed 3-wide cardinal doorways, wide circulation
//  aisles, strong per-suite density variety (from completely empty liminal
//  rooms to minimal, moderate, and full bullpens), and rare storytelling props
//  (wall-mounted chalkboards with diagrams or frantic scribbles, corkboards,
//  taped wall post-its, and scattered floor papers).
//
//  • Zero Backrooms_MetalPanel placeholder rows.
//  • 4 per-suite density tiers (Empty, Minimal, Moderate, Dense) × 5 archetypes
//    × 4-way suite rotation + independent bay dropouts, chair offsets, desk
//    clutter presets, and rare wall/floor story props.
//  • Empty & Minimal suites suppress random zone floor scatter so truly empty
//    rooms remain authentically empty (ceiling ExitSigns still spawn normally).
//  • 100% deterministic, thread-safe, allocation-free, and chunk-seam exact.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Layout_OfficeCubicles", menuName = "VoxelWorld/Backrooms/Layouts/Office Cubicle Suites")]
public class OfficeCubicleLayout : BackroomsLayoutStrategy
{
    private enum SuiteDensity
    {
        Empty,
        Minimal,
        Moderate,
        Dense
    }

    [Header("Suite & Cubicle Tuning")]
    [Tooltip("Edge length of each office suite in blocks (16 divides 48-block sectors into 3x3).")]
    [Range(12, 24)]
    public int suiteSize = 16;

    [Tooltip("Height of doorway openings (3 on 4-block walls leaves a 1-block header).")]
    [Range(2, 3)]
    public int doorHeight = 3;

    [Tooltip("Legacy fallback probability kept for backwards compatibility; superseded by per-suite density chances below.")]
    [Range(0f, 1f)]
    public float cubicleProbability = 0.88f;

    [Header("Per-Suite Density Variety")]
    [Tooltip("Fraction of office suites that are completely empty (bare carpet & yellow walls, with only rare stray traces).")]
    [Range(0f, 0.6f)]
    public float emptySuiteChance = 0.22f;

    [Tooltip("Fraction of office suites with very few objects (1 lone desk, or vacated rooms with just 1-2 cabinets/chairs/plants).")]
    [Range(0f, 0.6f)]
    public float minimalSuiteChance = 0.24f;

    [Tooltip("Fraction of office suites with moderate furnishing (executive offices, partial clusters, or half-empty bullpens). Remainder are Dense.")]
    [Range(0f, 0.6f)]
    public float moderateSuiteChance = 0.32f;

    [Header("Office Furniture Assets (Micro-Voxel Suite)")]
    [Tooltip("Fabric-upholstered acoustic cubicle divider replacing raw MetalPanel partitions.")]
    public VoxelBlockType cubicleDividerBlock;

    [Tooltip("2x1x1 multi-cell corporate office desk template.")]
    public MicroVoxelMultiBlockTemplate officeDeskTemplate;

    [Tooltip("Swivel office chair placed facing each desk.")]
    public VoxelBlockType officeChairBlock;

    [Tooltip("90s beige CRT PC workstation resting flush on top of desks.")]
    public VoxelBlockType retroPcBlock;

    [Tooltip("Articulated warm-glowing desk lamp resting flush on top of desks.")]
    public VoxelBlockType deskLampBlock;

    [Tooltip("Inbox paper stack, manila folder & coffee mug resting flush on desks.")]
    public VoxelBlockType paperTrayBlock;

    [Tooltip("Tall 4-drawer steel filing cabinet anchored to perimeter walls and divider ends.")]
    public VoxelBlockType filingCabinetBlock;

    [Tooltip("Dusty corporate potted plant for suite corners and L-pod anchors.")]
    public VoxelBlockType pottedPlantBlock;

    [Tooltip("Office water cooler for occasional suite break corners.")]
    public VoxelBlockType waterCoolerBlock;

    [Header("Rare Wall & Floor Story Props")]
    [Tooltip("2x1x1 eye-level chalkboard covered in corporate flowcharts, bar charts, and bulleted notes.")]
    public MicroVoxelMultiBlockTemplate chalkboardNotesTemplate;

    [Tooltip("2x1x1 eye-level chalkboard covered in rarer eerie tally marks, spirals, and frantic red scribbles.")]
    public MicroVoxelMultiBlockTemplate chalkboardFranticTemplate;

    [Tooltip("2x1x1 eye-level aluminum-framed corkboard covered in pinned memos and colorful post-it notes.")]
    public MicroVoxelMultiBlockTemplate corkboardPostItsTemplate;

    [Tooltip("1x1x1 eye-level taped memo & asymmetric cluster of post-it notes stuck directly on walls.")]
    public VoxelBlockType wallPostItsBlock;

    [Tooltip("1x1x1 low-profile scattered paperwork, manila folder, and stray post-its lying on carpet.")]
    public VoxelBlockType scatteredPapersBlock;

    [Tooltip("1x1x1 lone single yellowed document sheet lying off-center on the carpet.")]
    public VoxelBlockType singlePaperSheetBlock;

    [Tooltip("1x1x1 two misaligned dropped sheets (one with coffee ring stain) + stray blue sticky note.")]
    public VoxelBlockType twoLoosePapersBlock;

    [Tooltip("1x1x1 crumpled 3D paper wads beside a half-folded memo sheet.")]
    public VoxelBlockType crumpledPapersBlock;

    [Tooltip("1x1x1 spilled report stack in a dark binder sleeve with fanned sheets and a ballpoint pen.")]
    public VoxelBlockType droppedBinderStackBlock;

    // Thread-safe cached block IDs populated on main thread in Prepare()
    [System.NonSerialized] private byte _dividerId;
    [System.NonSerialized] private byte _deskLeftId;
    [System.NonSerialized] private byte _deskRightId;
    [System.NonSerialized] private byte _chairId;
    [System.NonSerialized] private byte _pcId;
    [System.NonSerialized] private byte _lampId;
    [System.NonSerialized] private byte _paperId;
    [System.NonSerialized] private byte _cabinetId;
    [System.NonSerialized] private byte _plantId;
    [System.NonSerialized] private byte _coolerId;
    [System.NonSerialized] private byte _chalkNotesL;
    [System.NonSerialized] private byte _chalkNotesR;
    [System.NonSerialized] private byte _chalkFranticL;
    [System.NonSerialized] private byte _chalkFranticR;
    [System.NonSerialized] private byte _corkL;
    [System.NonSerialized] private byte _corkR;
    [System.NonSerialized] private byte _wallPostItsId;
    [System.NonSerialized] private byte _scatteredPapersId;
    [System.NonSerialized] private byte _singlePaperId;
    [System.NonSerialized] private byte _twoLoosePapersId;
    [System.NonSerialized] private byte _crumpledPapersId;
    [System.NonSerialized] private byte _droppedBinderId;
    [System.NonSerialized] private bool _prepared;

    public override void Prepare()
    {
        _dividerId         = cubicleDividerBlock     != null ? cubicleDividerBlock.blockId     : (byte)0;
        _chairId           = officeChairBlock        != null ? officeChairBlock.blockId        : (byte)0;
        _pcId              = retroPcBlock            != null ? retroPcBlock.blockId            : (byte)0;
        _lampId            = deskLampBlock           != null ? deskLampBlock.blockId           : (byte)0;
        _paperId           = paperTrayBlock          != null ? paperTrayBlock.blockId          : (byte)0;
        _cabinetId         = filingCabinetBlock      != null ? filingCabinetBlock.blockId      : (byte)0;
        _plantId           = pottedPlantBlock        != null ? pottedPlantBlock.blockId        : (byte)0;
        _coolerId          = waterCoolerBlock        != null ? waterCoolerBlock.blockId        : (byte)0;
        _wallPostItsId     = wallPostItsBlock        != null ? wallPostItsBlock.blockId        : (byte)0;
        _scatteredPapersId = scatteredPapersBlock    != null ? scatteredPapersBlock.blockId    : (byte)0;
        _singlePaperId     = singlePaperSheetBlock   != null ? singlePaperSheetBlock.blockId   : (byte)0;
        _twoLoosePapersId  = twoLoosePapersBlock     != null ? twoLoosePapersBlock.blockId     : (byte)0;
        _crumpledPapersId  = crumpledPapersBlock     != null ? crumpledPapersBlock.blockId     : (byte)0;
        _droppedBinderId   = droppedBinderStackBlock != null ? droppedBinderStackBlock.blockId : (byte)0;

        ReadMultiBlockPair(officeDeskTemplate,        out _deskLeftId,    out _deskRightId);
        ReadMultiBlockPair(chalkboardNotesTemplate,   out _chalkNotesL,   out _chalkNotesR);
        ReadMultiBlockPair(chalkboardFranticTemplate, out _chalkFranticL, out _chalkFranticR);
        ReadMultiBlockPair(corkboardPostItsTemplate,  out _corkL,         out _corkR);

        _prepared = true;
    }

    private static void ReadMultiBlockPair(MicroVoxelMultiBlockTemplate tpl, out byte leftId, out byte rightId)
    {
        leftId  = 0;
        rightId = 0;
        if (tpl == null || tpl.cells == null) return;
        for (int i = 0; i < tpl.cells.Count; i++)
        {
            var c = tpl.cells[i];
            byte id = c.blockType != null ? c.blockType.blockId : c.blockId;
            if (id == 0) continue;
            if (c.localOffset == Vector3Int.zero)
                leftId = id;
            else if (c.localOffset == new Vector3Int(1, 0, 0))
                rightId = id;
        }
    }

    public override BackroomsColumnSpec Evaluate(in BackroomsLayoutContext ctx)
    {
        if (!_prepared) Prepare();

        int S = Mathf.Max(12, suiteSize);
        int lx = Mod(ctx.wx, S);
        int lz = Mod(ctx.wz, S);
        int sx = FloorDiv(ctx.wx, S);
        int sz = FloorDiv(ctx.wz, S);

        int doorMid = S / 2;
        int dH = Mathf.Clamp(doorHeight, 2, 3);

        // Low-X perimeter wall (shared cleanly across suite borders)
        if (lx == 0)
        {
            if (Mathf.Abs(lz - doorMid) <= 1)
                return BackroomsColumnSpec.Doorway(dH);
            return BackroomsColumnSpec.FullWall;
        }

        // Low-Z perimeter wall
        if (lz == 0)
        {
            if (Mathf.Abs(lx - doorMid) <= 1)
                return BackroomsColumnSpec.Doorway(dH);
            return BackroomsColumnSpec.FullWall;
        }

        SuiteDensity density = ResolveSuiteDensity(ctx.seed, sx, sz);
        bool suppressFloor = (density == SuiteDensity.Empty || density == SuiteDensity.Minimal);
        BackroomsColumnSpec openCell = suppressFloor ? BackroomsColumnSpec.OpenNoFloorProps : BackroomsColumnSpec.Open;

        // Subtle soffit lintel strip just inside doorways (never place furniture here!)
        if ((lx == 1 || lx == S - 1) && Mathf.Abs(lz - doorMid) <= 1)
        {
            var s = openCell;
            s.ceilingDrop = 1;
            return s;
        }
        if ((lz == 1 || lz == S - 1) && Mathf.Abs(lx - doorMid) <= 1)
        {
            var s = openCell;
            s.ceilingDrop = 1;
            return s;
        }

        // If furniture assets are unassigned (e.g. freshly created test asset), fall back gracefully
        if (_dividerId == 0 && _deskLeftId == 0)
            return openCell;

        int h = PosHash(ctx.seed, sx, sz, 6101);
        byte suiteRot = (byte)((h >> 12) & 3);

        // 1. Perimeter wall accents & eye-level wall boards/post-its along THIS suite's guaranteed owned walls (lx == 1, lz == 1)
        if (lx == 1 || lz == 1)
        {
            if (TryEvaluatePerimeterAccent(lx, lz, S, doorMid, density, suppressFloor, ctx.seed, sx, sz, out BackroomsColumnSpec wallSpec))
                return wallSpec;
            return openCell;
        }

        // 2. Interior furniture pods (only inside [3 .. S-3], preserving wide perimeter walkways!)
        BackroomsColumnSpec interiorSpec = openCell;
        if (S >= 16 && lx >= 3 && lx <= S - 3 && lz >= 3 && lz <= S - 3)
        {
            if (density == SuiteDensity.Empty)
            {
                interiorSpec = openCell;
            }
            else if (density == SuiteDensity.Minimal)
            {
                interiorSpec = EvaluateMinimalSuite(lx, lz, doorMid, suiteRot, ctx.seed, sx, sz, h);
            }
            else
            {
                // Inverse-rotate (lx, lz) around suite center (8, 8) into canonical local space (ux, uz)
                InverseRotateSuiteCoord(lx, lz, doorMid, suiteRot, out int ux, out int uz);

                bool isDense = (density == SuiteDensity.Dense);
                float bayScale = isDense ? 1.0f : 0.62f;

                int archetype;
                if (isDense)
                {
                    // Dense suites favor fuller multi-desk layouts (skip sparse Executive Office)
                    int densePick = (h >> 8) & 3; // 0, 1, 2, 3 -> Bullpen, Staggered, L-Cluster, Twin Pods
                    archetype = densePick == 3 ? 4 : densePick;
                }
                else
                {
                    // Moderate suites mix all 5 archetypes, with slightly higher weight on Executive & L-Cluster
                    int modPick = (h >> 8) % 6;
                    archetype = modPick == 5 ? 3 : modPick;
                }

                BackroomsColumnSpec localSpec = archetype switch
                {
                    0 => EvaluateBackToBackBullpen(ux, uz, bayScale, isDense, ctx.seed, sx, sz, h),
                    1 => EvaluateStaggeredDualRows(ux, uz, bayScale, isDense, ctx.seed, sx, sz, h),
                    2 => EvaluateLShapedCornerCluster(ux, uz, bayScale, isDense, ctx.seed, sx, sz, h),
                    3 => EvaluateExecutiveOffice(ux, uz, ctx.seed, sx, sz, h),
                    _ => EvaluateTwinInwardPods(ux, uz, bayScale, ctx.seed, sx, sz, h)
                };

                if (localSpec.customWallBlock != 0)
                {
                    localSpec.customWallRotation = (byte)((localSpec.customWallRotation + suiteRot) & 3);
                    if (localSpec.upperPropBlock != 0)
                        localSpec.upperPropRotation = (byte)((localSpec.upperPropRotation + suiteRot) & 3);
                    interiorSpec = localSpec;
                }
            }
        }

        if (interiorSpec.customWallBlock != 0 || interiorSpec.upperPropBlock != 0)
            return interiorSpec;

        // 3. Occasional scattered papers / single sheets / crumpled balls lying low on open carpet floor (never in doorway aprons)
        if (HasAnyFloorPaper() &&
            lx >= 2 && lx <= S - 2 && lz >= 2 && lz <= S - 2 &&
            !(Mathf.Abs(lx - doorMid) <= 1 && (lz <= 2 || lz >= S - 2)) &&
            !(Mathf.Abs(lz - doorMid) <= 1 && (lx <= 2 || lx >= S - 2)))
        {
            if (TryEvaluateScatteredPaper(lx, lz, S, density, suppressFloor, ctx.seed, sx, sz, out BackroomsColumnSpec paperSpec))
                return paperSpec;
        }

        return openCell;
    }

    private SuiteDensity ResolveSuiteDensity(int seed, int sx, int sz)
    {
        float r = Hash01(seed, sx, sz, 6105);
        float cEmpty = Mathf.Clamp01(emptySuiteChance);
        float cMin   = Mathf.Clamp01(minimalSuiteChance);
        float cMod   = Mathf.Clamp01(moderateSuiteChance);

        if (r < cEmpty) return SuiteDensity.Empty;
        if (r < cEmpty + cMin) return SuiteDensity.Minimal;
        if (r < cEmpty + cMin + cMod) return SuiteDensity.Moderate;
        return SuiteDensity.Dense;
    }

    // ── Archetype 0: Back-to-Back 4-Bay Bullpen Pod ──────────────────────────

    private BackroomsColumnSpec EvaluateBackToBackBullpen(
        int ux, int uz, float bayScale, bool isDense, int seed, int sx, int sz, int suiteHash)
    {
        // Central East-West fabric acoustic divider spine along uz = 8, ux = 5..10
        if (uz == 8 && ux >= 5 && ux <= 10 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 0);

        // End-cap anchors at (4, 8) and (11, 8)
        if (uz == 8 && ux == 4)
            return PickEndCapProp(seed, sx, sz, 11, facingRot: 3, isDense ? 1.0f : 0.65f);
        if (uz == 8 && ux == 11)
            return PickEndCapProp(seed, sx, sz, 12, facingRot: 1, isDense ? 1.0f : 0.65f);

        // Optional perpendicular privacy fin between NW/NE or SW/SE bays
        if (isDense && (suiteHash & 0x10000) != 0 && ux == 7 && (uz == 7 || uz == 9) && _dividerId != 0)
        {
            bool northSide = (suiteHash & 0x20000) != 0;
            if ((northSide && uz == 9) || (!northSide && uz == 7))
                return BackroomsColumnSpec.Furniture(_dividerId, 1);
        }

        // 4 independent workstation bays with density-scaled presence
        if (TryDeskWithChair(ux, uz, 5, 9,  deskRot: 0, bayPresentChance: 0.88f * bayScale, seed, sx, sz, bayId: 0, out var s0)) return s0;
        if (TryDeskWithChair(ux, uz, 9, 9,  deskRot: 0, bayPresentChance: 0.84f * bayScale, seed, sx, sz, bayId: 1, out var s1)) return s1;
        if (TryDeskWithChair(ux, uz, 6, 7,  deskRot: 2, bayPresentChance: 0.84f * bayScale, seed, sx, sz, bayId: 2, out var s2)) return s2;
        if (TryDeskWithChair(ux, uz, 10, 7, deskRot: 2, bayPresentChance: 0.88f * bayScale, seed, sx, sz, bayId: 3, out var s3)) return s3;

        return BackroomsColumnSpec.Open;
    }

    // ── Archetype 1: Staggered Dual-Row Workstations ─────────────────────────

    private BackroomsColumnSpec EvaluateStaggeredDualRows(
        int ux, int uz, float bayScale, bool isDense, int seed, int sx, int sz, int suiteHash)
    {
        // South staggered divider run: uz = 5, ux = 4..8
        if (uz == 5 && ux >= 4 && ux <= 8 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 0);
        if (uz == 5 && ux == 9)
            return PickEndCapProp(seed, sx, sz, 21, facingRot: 1, isDense ? 1.0f : 0.60f);

        // North staggered divider run (offset +3 in X): uz = 11, ux = 7..11
        if (uz == 11 && ux >= 7 && ux <= 11 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 0);
        if (uz == 11 && ux == 6)
            return PickEndCapProp(seed, sx, sz, 22, facingRot: 3, isDense ? 1.0f : 0.60f);

        // Desks facing into the central open corridor & outward
        if (TryDeskWithChair(ux, uz, 5, 6,  deskRot: 0, bayPresentChance: 0.92f * bayScale, seed, sx, sz, bayId: 10, out var s0)) return s0;
        if (TryDeskWithChair(ux, uz, 8, 4,  deskRot: 2, bayPresentChance: 0.72f * bayScale, seed, sx, sz, bayId: 11, out var s1)) return s1;
        if (TryDeskWithChair(ux, uz, 10, 10, deskRot: 2, bayPresentChance: 0.92f * bayScale, seed, sx, sz, bayId: 12, out var s2)) return s2;
        if (TryDeskWithChair(ux, uz, 7, 12, deskRot: 0, bayPresentChance: 0.72f * bayScale, seed, sx, sz, bayId: 13, out var s3)) return s3;

        return BackroomsColumnSpec.Open;
    }

    // ── Archetype 2: L-Shaped Corner Workstation Cluster + Offset Island ─────

    private BackroomsColumnSpec EvaluateLShapedCornerCluster(
        int ux, int uz, float bayScale, bool isDense, int seed, int sx, int sz, int suiteHash)
    {
        // Corner anchor at (4, 5) — plant or filing cabinet (rot=2 backs onto (4,6) divider wing!)
        if (ux == 4 && uz == 5)
        {
            bool usePlant = ((suiteHash >> 14) & 1) == 0;
            if (usePlant && _plantId != 0)
                return BackroomsColumnSpec.Furniture(_plantId, (byte)((suiteHash >> 17) & 3));
            if (_cabinetId != 0)
                return BackroomsColumnSpec.Furniture(_cabinetId, 2);
            if (_dividerId != 0)
                return BackroomsColumnSpec.Furniture(_dividerId, 0);
        }

        // South divider wing: uz = 5, ux = 5..9
        if (uz == 5 && ux >= 5 && ux <= 9 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 0);

        // West divider wing: ux = 4, uz = 6..10
        if (ux == 4 && uz >= 6 && uz <= 10 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 1);

        // Two orthogonal desks nestled cleanly inside the L-bay
        if (TryDeskWithChair(ux, uz, 6, 6, deskRot: 0, bayPresentChance: Mathf.Min(1f, 0.95f * bayScale + 0.20f), seed, sx, sz, bayId: 20, out var s0)) return s0;
        if (TryDeskWithChair(ux, uz, 5, 9, deskRot: 1, bayPresentChance: 0.90f * bayScale, seed, sx, sz, bayId: 21, out var s1)) return s1;

        // Opposing NE mini-bay (common in Dense, rarer in Moderate)
        int neHash = PosHash(seed, sx, sz, 6222);
        int neThreshold = isDense ? 215 : 100;
        if ((neHash & 0xFF) < neThreshold)
        {
            if (uz == 11 && (ux == 10 || ux == 11) && _dividerId != 0)
                return BackroomsColumnSpec.Furniture(_dividerId, 0);
            if (TryDeskWithChair(ux, uz, 11, 10, deskRot: 2, bayPresentChance: 1.0f, seed, sx, sz, bayId: 22, out var s2)) return s2;
        }

        return BackroomsColumnSpec.Open;
    }

    // ── Archetype 3: Executive / Supervisor Suite (Spacious & Liminal) ───────

    private BackroomsColumnSpec EvaluateExecutiveOffice(int ux, int uz, int seed, int sx, int sz, int suiteHash)
    {
        // Privacy backdrop divider behind executive seat: uz = 5, ux = 6..8
        if (uz == 5 && ux >= 6 && ux <= 8 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 0);
        if (uz == 5 && ux == 5 && _plantId != 0 && ((suiteHash >> 15) & 1) == 0)
            return BackroomsColumnSpec.Furniture(_plantId, 0);
        if (uz == 5 && ux == 9 && _cabinetId != 0 && ((suiteHash >> 16) & 1) == 0)
            return BackroomsColumnSpec.Furniture(_cabinetId, 1); // backs flush against (8,5) divider!

        // Executive desk at (7,7) & (6,7) with rotY = 2
        if (TryDeskWithChair(ux, uz, 7, 7, deskRot: 2, bayPresentChance: 1.0f, seed, sx, sz, bayId: 30, out var deskSpec))
            return deskSpec;

        // Occasional visitor chair facing the executive across the desk
        if (ux == 6 && uz == 9 && _chairId != 0 && Hash01(seed, sx, sz, 6331) < 0.60f)
            return BackroomsColumnSpec.Furniture(_chairId, 2);

        return BackroomsColumnSpec.Open;
    }

    // ── Archetype 4: Twin Facing-Inward Pods (Open Central Aisle) ────────────

    private BackroomsColumnSpec EvaluateTwinInwardPods(
        int ux, int uz, float bayScale, int seed, int sx, int sz, int suiteHash)
    {
        // West & East acoustic divider wings framing a wide 2-block central aisle (ux = 7..8)
        if (ux == 4 && uz >= 5 && uz <= 10 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 1);
        if (ux == 11 && uz >= 5 && uz <= 10 && _dividerId != 0)
            return BackroomsColumnSpec.Furniture(_dividerId, 1);

        if (TryDeskWithChair(ux, uz, 5, 7,  deskRot: 1, bayPresentChance: 0.90f * bayScale, seed, sx, sz, bayId: 40, out var s0)) return s0;
        if (TryDeskWithChair(ux, uz, 5, 10, deskRot: 1, bayPresentChance: 0.78f * bayScale, seed, sx, sz, bayId: 41, out var s1)) return s1;
        if (TryDeskWithChair(ux, uz, 10, 6, deskRot: 3, bayPresentChance: 0.90f * bayScale, seed, sx, sz, bayId: 42, out var s2)) return s2;
        if (TryDeskWithChair(ux, uz, 10, 9, deskRot: 3, bayPresentChance: 0.78f * bayScale, seed, sx, sz, bayId: 43, out var s3)) return s3;

        return BackroomsColumnSpec.Open;
    }

    // ── Minimal / Partially Vacated Liminal Suite ────────────────────────────

    private BackroomsColumnSpec EvaluateMinimalSuite(
        int lx, int lz, int center, byte suiteRot, int seed, int sx, int sz, int suiteHash)
    {
        // 3 sparse variants:
        //   0 (~45%): One lone forgotten desk (50% with 2-panel divider, 50% freestanding) + optional chair
        //   1 (~35%): Completely cleared center floor (only occasional perimeter cabinet/plant/board/papers)
        //   2 (~20%): 1-2 abandoned swivel chairs left stranded in the middle of the room
        int variant = (suiteHash >> 18) % 20;
        if (variant >= 9 && variant < 16)
            return BackroomsColumnSpec.OpenNoFloorProps;

        InverseRotateSuiteCoord(lx, lz, center, suiteRot, out int ux, out int uz);
        BackroomsColumnSpec local = BackroomsColumnSpec.OpenNoFloorProps;

        if (variant < 9)
        {
            bool withDivider = ((suiteHash >> 16) & 1) == 0;
            if (withDivider && uz == 6 && (ux == 6 || ux == 7) && _dividerId != 0)
                local = BackroomsColumnSpec.Furniture(_dividerId, 0, suppressFloorProps: true);
            else if (TryDeskWithChair(ux, uz, 6, 7, deskRot: 0, bayPresentChance: 1.0f, seed, sx, sz, bayId: 50, out var ds))
            {
                ds.suppressZoneFloorProps = true;
                local = ds;
            }
        }
        else
        {
            // Stranded forgotten chair(s)
            if (_chairId != 0)
            {
                if (ux == 7 && uz == 8)
                    local = BackroomsColumnSpec.Furniture(_chairId, (byte)((suiteHash >> 20) & 3), suppressFloorProps: true);
                else if (ux == 9 && uz == 7 && ((suiteHash >> 22) & 1) == 0)
                    local = BackroomsColumnSpec.Furniture(_chairId, (byte)((suiteHash >> 23) & 3), suppressFloorProps: true);
            }
        }

        if (local.customWallBlock != 0)
        {
            local.customWallRotation = (byte)((local.customWallRotation + suiteRot) & 3);
            if (local.upperPropBlock != 0)
                local.upperPropRotation = (byte)((local.upperPropRotation + suiteRot) & 3);
        }
        return local;
    }

    // ── Perimeter Wall Accents, Eye-Level Wall Boards & Wall Post-Its ────────

    private bool TryEvaluatePerimeterAccent(
        int lx, int lz, int S, int doorMid,
        SuiteDensity density, bool suppressFloor,
        int seed, int sx, int sz,
        out BackroomsColumnSpec spec)
    {
        spec = suppressFloor ? BackroomsColumnSpec.OpenNoFloorProps : BackroomsColumnSpec.Open;

        // Keep wide doorway aprons 100% unobstructed
        if (Mathf.Abs(lx - doorMid) <= 2 || Mathf.Abs(lz - doorMid) <= 2)
            return false;

        // 1. Rare 2x1x1 Eye-Level Wall Boards (ChalkboardNotes / CorkboardPostIts / ChalkboardFrantic)
        //    Evaluated FIRST so floor cabinets NEVER collide with or sit underneath a wall board.
        if (S >= 16 && TryEvaluateWallBoard(lx, lz, S, density, suppressFloor, seed, sx, sz, out spec))
            return true;

        // 2. Occasional 1x1x1 Wall Post-Its & Taped Memos on disjoint guaranteed wall cells (2, 5, S-5, S-2)
        if (S >= 16 && _wallPostItsId != 0 && TryEvaluateWallPostIt(lx, lz, S, density, suppressFloor, seed, sx, sz, out spec))
            return true;

        // Empty suites never get floor furniture along walls!
        if (density == SuiteDensity.Empty)
            return false;

        // 3. Guaranteed inner corner (1, 1) bounded by THIS suite's lx==0 and lz==0 solid walls
        if (lx == 1 && lz == 1)
        {
            float plantChance  = density == SuiteDensity.Minimal ? 0.16f : (density == SuiteDensity.Moderate ? 0.28f : 0.38f);
            float coolerChance = density == SuiteDensity.Minimal ? 0.06f : (density == SuiteDensity.Moderate ? 0.14f : 0.18f);
            float r = Hash01(seed, sx, sz, 6500);
            if (r < plantChance && _plantId != 0)
            {
                spec = BackroomsColumnSpec.Furniture(_plantId, (byte)(PosHash(seed, sx, sz, 6520) & 3), suppressFloorProps: suppressFloor);
                return true;
            }
            if (r < plantChance + coolerChance && _coolerId != 0)
            {
                spec = BackroomsColumnSpec.Furniture(_coolerId, ((PosHash(seed, sx, sz, 6525) & 1) == 0) ? (byte)0 : (byte)1, suppressFloorProps: suppressFloor);
                return true;
            }
            return false;
        }

        // 4. Guaranteed flush-against-wall filing cabinets on lx==1 (wall at -X) and lz==1 (wall at -Z)
        if (_cabinetId == 0) return false;

        float cabChance = density == SuiteDensity.Minimal ? 0.10f : (density == SuiteDensity.Moderate ? 0.18f : 0.28f);

        if (lx == 1 && (lz == 3 || lz == 4 || lz == S - 4 || lz == S - 3))
        {
            if (Hash01(seed, sx, sz, 6600 + lz) < cabChance)
            {
                spec = BackroomsColumnSpec.Furniture(_cabinetId, 1, suppressFloorProps: suppressFloor); // wall at -X -> face +X
                return true;
            }
        }
        else if (lz == 1 && (lx == 3 || lx == 4 || lx == S - 4 || lx == S - 3))
        {
            if (Hash01(seed, sx, sz, 6660 + lx) < cabChance)
            {
                spec = BackroomsColumnSpec.Furniture(_cabinetId, 0, suppressFloorProps: suppressFloor); // wall at -Z -> face +Z
                return true;
            }
        }

        return false;
    }

    private bool TryEvaluateWallBoard(
        int lx, int lz, int S, SuiteDensity density, bool suppressFloor,
        int seed, int sx, int sz, out BackroomsColumnSpec spec)
    {
        spec = default;
        if (density == SuiteDensity.Empty) return false;

        bool hasNotes   = _chalkNotesL != 0 && _chalkNotesR != 0;
        bool hasFrantic = _chalkFranticL != 0 && _chalkFranticR != 0;
        bool hasCork    = _corkL != 0 && _corkR != 0;
        if (!hasNotes && !hasFrantic && !hasCork) return false;

        float chance = density switch
        {
            SuiteDensity.Minimal  => 0.16f,
            SuiteDensity.Moderate => 0.30f,
            SuiteDensity.Dense    => 0.44f,
            _                     => 0f
        };

        if (Hash01(seed, sx, sz, 6810) >= chance)
            return false;

        // 4 guaranteed solid wall spans (strictly clear of doorways 6..10 and corner (1,1)):
        //   Slot 0 (South wall, rot=0): Left (3,1),   Right (4,1)
        //   Slot 1 (South wall, rot=0): Left (S-4,1), Right (S-3,1)
        //   Slot 2 (West wall,  rot=1): Left (1,4),   Right (1,3)   [RotateCellOffsetY((1,0,0), 1) == (0,0,-1)]
        //   Slot 3 (West wall,  rot=1): Left (1,S-3), Right (1,S-4)
        int slot = PosHash(seed, sx, sz, 6812) & 3;
        bool isLeft = false;
        bool matched = false;
        byte rot = 0;

        switch (slot)
        {
            case 0:
                if (lz == 1 && (lx == 3 || lx == 4)) { matched = true; isLeft = (lx == 3); rot = 0; }
                break;
            case 1:
                if (lz == 1 && (lx == S - 4 || lx == S - 3)) { matched = true; isLeft = (lx == S - 4); rot = 0; }
                break;
            case 2:
                if (lx == 1 && (lz == 4 || lz == 3)) { matched = true; isLeft = (lz == 4); rot = 1; }
                break;
            default:
                if (lx == 1 && (lz == S - 3 || lz == S - 4)) { matched = true; isLeft = (lz == S - 3); rot = 1; }
                break;
        }

        if (!matched) return false;

        // Choose board variant: 44% ChalkboardNotes, 36% CorkboardPostIts, 20% rarer ChalkboardFrantic
        float varRoll = Hash01(seed, sx, sz, 6815);
        byte leftId, rightId;
        if (varRoll < 0.44f && hasNotes)
        {
            leftId = _chalkNotesL; rightId = _chalkNotesR;
        }
        else if (varRoll < 0.80f && hasCork)
        {
            leftId = _corkL; rightId = _corkR;
        }
        else if (hasFrantic)
        {
            leftId = _chalkFranticL; rightId = _chalkFranticR;
        }
        else if (hasNotes)
        {
            leftId = _chalkNotesL; rightId = _chalkNotesR;
        }
        else
        {
            leftId = _corkL; rightId = _corkR;
        }

        spec = BackroomsColumnSpec.WallMounted(isLeft ? leftId : rightId, rot, suppressFloorProps: true);
        return true;
    }

    private bool TryEvaluateWallPostIt(
        int lx, int lz, int S, SuiteDensity density, bool suppressFloor,
        int seed, int sx, int sz, out BackroomsColumnSpec spec)
    {
        spec = default;

        // Map (lx, lz) onto 8 disjoint guaranteed wall slots never overlapping boards/cabinets (3,4,S-4,S-3)
        int slotIdx = -1;
        byte rot = 0;
        if (lz == 1)
        {
            rot = 0;
            if (lx == 2)          slotIdx = 0;
            else if (lx == 5)     slotIdx = 1;
            else if (lx == S - 5) slotIdx = 2;
            else if (lx == S - 2) slotIdx = 3;
        }
        else if (lx == 1)
        {
            rot = 1;
            if (lz == 2)          slotIdx = 4;
            else if (lz == 5)     slotIdx = 5;
            else if (lz == S - 5) slotIdx = 6;
            else if (lz == S - 2) slotIdx = 7;
        }

        if (slotIdx < 0) return false;

        float suiteChance;
        int maxNotes;
        switch (density)
        {
            case SuiteDensity.Empty:    suiteChance = 0.05f; maxNotes = 1; break;
            case SuiteDensity.Minimal:  suiteChance = 0.22f; maxNotes = 1; break;
            case SuiteDensity.Moderate: suiteChance = 0.34f; maxNotes = 2; break;
            default:                    suiteChance = 0.46f; maxNotes = 2; break;
        }

        if (Hash01(seed, sx, sz, 6840) >= suiteChance)
            return false;

        int h = PosHash(seed, sx, sz, 6844);
        int chosen0 = h & 7;
        if (slotIdx == chosen0)
        {
            spec = BackroomsColumnSpec.WallMounted(_wallPostItsId, rot, suppressFloorProps: true);
            return true;
        }

        if (maxNotes >= 2 && ((h >> 8) & 1) == 0)
        {
            int chosen1 = (chosen0 + 1 + ((h >> 10) % 7)) & 7;
            if (slotIdx == chosen1)
            {
                spec = BackroomsColumnSpec.WallMounted(_wallPostItsId, rot, suppressFloorProps: true);
                return true;
            }
        }

        return false;
    }

    private bool HasAnyFloorPaper()
    {
        return _singlePaperId != 0 || _twoLoosePapersId != 0 || _crumpledPapersId != 0 ||
               _scatteredPapersId != 0 || _droppedBinderId != 0;
    }

    private byte PickFloorPaperVariant(int spotHash, SuiteDensity density)
    {
        int roll = (spotHash >> 22) % 100;
        byte preferred;

        if (density == SuiteDensity.Empty)
        {
            // Bare empty suites strongly favor a single lone sheet or crumpled wad (never big piles)
            if (roll < 72)      preferred = _singlePaperId;
            else if (roll < 92) preferred = _crumpledPapersId;
            else                preferred = _twoLoosePapersId;
        }
        else if (density == SuiteDensity.Minimal)
        {
            // Minimal suites mostly get single sheets, crumpled wads, or 2 loose pages
            if (roll < 56)      preferred = _singlePaperId;
            else if (roll < 78) preferred = _crumpledPapersId;
            else if (roll < 96) preferred = _twoLoosePapersId;
            else                preferred = _scatteredPapersId;
        }
        else if (density == SuiteDensity.Moderate)
        {
            // Moderate suites: small/subtle papers dominate (~86%), larger piles stay genuinely rare (~14%)
            if (roll < 46)      preferred = _singlePaperId;
            else if (roll < 68) preferred = _twoLoosePapersId;
            else if (roll < 86) preferred = _crumpledPapersId;
            else if (roll < 95) preferred = _scatteredPapersId;
            else                preferred = _droppedBinderId;
        }
        else
        {
            // Dense suites: small papers still lead (~80%), fuller clusters appear occasionally (~20%)
            if (roll < 38)      preferred = _singlePaperId;
            else if (roll < 62) preferred = _twoLoosePapersId;
            else if (roll < 80) preferred = _crumpledPapersId;
            else if (roll < 92) preferred = _scatteredPapersId;
            else                preferred = _droppedBinderId;
        }

        if (preferred != 0) return preferred;
        if (_singlePaperId != 0) return _singlePaperId;
        if (_twoLoosePapersId != 0) return _twoLoosePapersId;
        if (_crumpledPapersId != 0) return _crumpledPapersId;
        if (_scatteredPapersId != 0) return _scatteredPapersId;
        return _droppedBinderId;
    }

    private bool TryEvaluateScatteredPaper(
        int lx, int lz, int S, SuiteDensity density, bool suppressFloor,
        int seed, int sx, int sz, out BackroomsColumnSpec spec)
    {
        spec = default;

        float suiteChance;
        int minSpots, maxSpots;
        switch (density)
        {
            case SuiteDensity.Empty:    suiteChance = 0.08f; minSpots = 1; maxSpots = 1; break;
            case SuiteDensity.Minimal:  suiteChance = 0.40f; minSpots = 1; maxSpots = 2; break;
            case SuiteDensity.Moderate: suiteChance = 0.52f; minSpots = 1; maxSpots = 3; break;
            default:                    suiteChance = 0.64f; minSpots = 2; maxSpots = 4; break;
        }

        if (Hash01(seed, sx, sz, 6870) >= suiteChance)
            return false;

        int span = S - 3; // [2 .. S-2] inclusive => S - 3 values
        int count = minSpots + (PosHash(seed, sx, sz, 6872) % (maxSpots - minSpots + 1));
        for (int i = 0; i < count; i++)
        {
            int ph = PosHash(seed, sx, sz, 6880 + i * 19);
            int px = 2 + (ph % span);
            int pz = 2 + ((ph >> 10) % span);
            if (lx == px && lz == pz)
            {
                byte paperId = PickFloorPaperVariant(ph, density);
                if (paperId == 0) return false;
                byte rot = (byte)((ph >> 20) & 3);
                spec = BackroomsColumnSpec.Furniture(paperId, rot, suppressFloorProps: suppressFloor);
                return true;
            }
        }

        return false;
    }

    // ── Desk + Chair + Desktop Clutter Helper (Mathematically Exact Rotations) ─

    private bool TryDeskWithChair(
        int ux, int uz,
        int originX, int originZ,
        byte deskRot,
        float bayPresentChance,
        int seed, int sx, int sz, int bayId,
        out BackroomsColumnSpec spec)
    {
        spec = BackroomsColumnSpec.Open;
        if (_deskLeftId == 0 || _deskRightId == 0) return false;

        int bh = PosHash(seed, sx, sz, 6700 + bayId * 17);
        if (bayPresentChance < 0.999f && ((bh & 0xFFFF) / 65536f) >= bayPresentChance)
            return false;

        Vector3Int rightOff = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), deskRot);
        int rx = originX + rightOff.x;
        int rz = originZ + rightOff.z;

        // Match Desk Cell 0 (Left / Knee-Well) or Cell 1 (Right / Drawer Pedestal)
        if ((ux == originX && uz == originZ) || (ux == rx && uz == rz))
        {
            bool isLeft = (ux == originX && uz == originZ);
            byte deskBlockId = isLeft ? _deskLeftId : _deskRightId;
            ResolveDeskClutter(bh, deskRot, isLeft, out byte upperId, out byte upperRot);
            spec = BackroomsColumnSpec.Furniture(deskBlockId, deskRot, upperId, upperRot);
            return true;
        }

        // Match Paired Office Chair seated in front of the desk (with subtle lived-in offset & angle variation)
        if (_chairId != 0)
        {
            // 88% of desks have a chair; 12% missing chair for abandoned liminal feel
            if (((bh >> 16) & 0xFF) < 224)
            {
                ForwardXZ(deskRot, out int fx, out int fz);
                // 75% centered at knee-well (origin + fwd), 25% slightly shifted right (right + fwd)
                bool shiftedRight = ((bh >> 24) & 3) == 0;
                int cx = (shiftedRight ? rx : originX) + fx;
                int cz = (shiftedRight ? rz : originZ) + fz;

                if (ux == cx && uz == cz)
                {
                    // Face directly toward desk ((deskRot + 2) & 3), with occasional slight quarter-turn as if pushed aside
                    byte chairRot = (byte)((deskRot + 2) & 3);
                    int angleRoll = (bh >> 26) & 7;
                    if (angleRoll == 0) chairRot = (byte)((chairRot + 1) & 3);
                    else if (angleRoll == 1) chairRot = (byte)((chairRot + 3) & 3);

                    spec = BackroomsColumnSpec.Furniture(_chairId, chairRot);
                    return true;
                }
            }
        }

        return false;
    }

    private void ResolveDeskClutter(int bayHash, byte deskRot, bool isLeftCell, out byte upperId, out byte upperRot)
    {
        upperId  = 0;
        upperRot = deskRot;

        int preset = (bayHash >> 8) % 100;

        if (preset < 34)
        {
            // Standard workstation: CRT PC on left (knee-well) + Paper Tray on right
            if (isLeftCell && _pcId != 0)
            {
                upperId  = _pcId;
                upperRot = deskRot;
            }
            else if (!isLeftCell && _paperId != 0)
            {
                upperId  = _paperId;
                upperRot = (byte)((deskRot + ((bayHash >> 20) & 3)) & 3);
            }
        }
        else if (preset < 58)
        {
            // Illuminated late-night workstation: CRT PC on left + warm Desk Lamp angled inward on right
            if (isLeftCell && _pcId != 0)
            {
                upperId  = _pcId;
                upperRot = deskRot;
            }
            else if (!isLeftCell && _lampId != 0)
            {
                upperId  = _lampId;
                upperRot = (byte)((deskRot + 3) & 3); // angled left toward the CRT/keyboard
            }
        }
        else if (preset < 74)
        {
            // Clerical paperwork desk: Paper Tray on left + warm Desk Lamp on right
            if (isLeftCell && _paperId != 0)
            {
                upperId  = _paperId;
                upperRot = deskRot;
            }
            else if (!isLeftCell && _lampId != 0)
            {
                upperId  = _lampId;
                upperRot = (byte)((deskRot + 3) & 3);
            }
        }
        else if (preset < 86)
        {
            // Minimal terminal: CRT PC only on left
            if (isLeftCell && _pcId != 0)
            {
                upperId  = _pcId;
                upperRot = deskRot;
            }
        }
        // Else (~14%): empty abandoned laminate desk!
    }

    private BackroomsColumnSpec PickEndCapProp(int seed, int sx, int sz, int salt, byte facingRot, float scale = 1.0f)
    {
        float r = Hash01(seed, sx, sz, 6400 + salt);
        if (r < 0.45f * scale && _cabinetId != 0)
            return BackroomsColumnSpec.Furniture(_cabinetId, facingRot);
        if (r < 0.72f * scale && _plantId != 0)
            return BackroomsColumnSpec.Furniture(_plantId, (byte)(PosHash(seed, sx, sz, 6450 + salt) & 3));
        return BackroomsColumnSpec.Open;
    }

    // ── Exact 4-Way Suite Coordinate Helpers ─────────────────────────────────

    private static void InverseRotateSuiteCoord(int lx, int lz, int center, byte suiteRot, out int ux, out int uz)
    {
        int dx = lx - center;
        int dz = lz - center;
        switch (suiteRot & 3)
        {
            case 1: ux = center - dz; uz = center + dx; break; // inverse of +90° CW
            case 2: ux = center - dx; uz = center - dz; break; // inverse of 180°
            case 3: ux = center + dz; uz = center - dx; break; // inverse of +270° CW
            default: ux = lx;         uz = lz;          break;
        }
    }

    private static void ForwardXZ(byte rotY, out int fx, out int fz)
    {
        switch (rotY & 3)
        {
            case 1: fx = 1;  fz = 0;  break; // +X
            case 2: fx = 0;  fz = -1; break; // -Z
            case 3: fx = -1; fz = 0;  break; // -X
            default: fx = 0; fz = 1;  break; // +Z
        }
    }
}
