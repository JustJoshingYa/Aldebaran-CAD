using System;
using System.Collections.Generic;
using CardboardXR.Hands;
using CardboardXR.Stereo;
using CardboardXR.Telemetry;
using CardboardXR.UI;
using TMPro;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // Workshop: build parts on your table to the millimetre, then export them as an STL file for 3D
    // printing. Input comes through WorkshopInput, the same on every device (CoreInput here: the hand's
    // ray, a gamepad, the mouse in the editor, or the gaze), so the CAD code doesn't depend on any of
    // them. The hand is the mouse (HandPointer): a ray comes out of it, pinching clicks what it's on,
    // and without a tracked hand the gaze points instead. Point at the table and pinch: a 300 mm
    // workbench with a 10 mm grid is anchored there (Core's Placer). The tools are on a ring orbiting
    // the user (ToolRing), centred on the bench, laid out like Onshape's toolbar, one bar per mode:
    //   - Part studio: Undo/Redo | Sketch, Extrude, Cut | Box, Cylinder, Sphere, Wedge | Copy, Color,
    //     Delete | Subtract (the part's shape out of those it overlaps), Shell, Push/pull, Drop (onto
    //     what's under it) | Grid, Snap, Bench, Export. Shell previews the part hollowed (Shell bar:
    //     Cancel | Thinner, Thicker | Done): the dial sets the wall in 0.5 mm steps, and selecting a
    //     face (outlined under the pointer, orange when open) opens or closes it. Face tools (modes,
    //     PartFaces): Push/pull drags one face of any part; Hole drills a hole (the dial sizes it)
    //     straight through the part where it points; Place on stands the selected part on a face of
    //     another, or the bench. Extrude with no sketch picks a face and grows a new part out of it
    //     (with the depth stage); Cut with no sketch opens Sketch. Point at a part and pinch to select it, holding the pinch
    //     to slide it (controllers: hold grip instead); or pinch with the fingers on or next to a part to move it by hand. Moves snap to
    //     the grid. The selected part has handles (PartHandles): arrows for width, depth and height,
    //     a corner cube to scale it all, and a knob on a ring to turn it; touch one and squeeze, or
    //     point at one and select, then drag. Until the bench is down a card says to place it, with
    //     its outline where it would go (BenchGuide).
    //   - Sketch: Undo/Redo | Line, Rectangle, Centre rectangle, Circle, Polygon (tap again for 3 to 8
    //     sides) | Origin, Erase | Extrude, Cut, Clear | Grid, Snap | Done. Extrude and Cut then ask
    //     what and how far (Depth bar: Cancel, Through all, Done): select the closed shapes to use
    //     (and, for Extrude, faces of parts), again to drop one, previewing the result; drag or turn
    //     the dial for the depth; Done makes it. Shapes not picked stay. A cut with a depth is a pocket. A new sketch goes where the next pinch points: on the bench, or on a flat face of a
    //     part (top, side, end), with its origin where the pinch was, snapped (SketchPlane). Positions
    //     in it are measured from that origin. Origin chooses again while the sketch is empty.
    //     Drawing works like a mouse where the ray meets the sketch: a pinch places the entity's origin
    //     (a line's start, a rectangle's corner, a circle's centre, marked with x/z axes) and the next
    //     finishes it; pressing, dragging and letting go works too. Lines chain until one ends on an
    //     existing point or the same point is pinched twice. Points snap to the grid or to an existing
    //     end, corner or centre. Closed shapes (rectangles, circles, lines joined end to end into a
    //     loop) turn blue. Extrude makes each a part 10 mm tall out of the face (a box, a cylinder, or
    //     an extrusion of the outline); Cut takes each out of the parts it passes through, into the
    //     face (or up from the bench), as a hole or pocket (CutData, Csg). Either goes back to the
    //     part studio.
    // The panel to the left of the ring shows a hint and the selected part's numbers, with -/+ buttons
    // for exact sizes, positions and angles; the active one is highlighted, and the dial (a thumbstick
    // up/down, the mouse wheel or the arrow keys) steps it with a haptic tick, sideways turning the
    // part. Confirm/Cancel/Undo/Redo are buttons too (gamepad Y/B/shoulders, Enter/Escape/Ctrl+Z/Y).
    // In the editor a click with no bench yet puts one on a pretend table. Undo covers parts and the sketch. Export STL writes every
    // part, in millimetres with Z up, to the app's files. The model is kept in the bench's space, so
    // moving the bench moves it too. Logs [Workshop].
    public class WorkshopDemo : Demo, IWorkshopInteraction
    {
        enum Mode
        {
            Part,
            Sketch,
        }

        // A part studio tool that works on what the pointer is on: a face of a part (Push/pull, and
        // Extrude with no sketch), or a point on a surface (Place, Hole).
        enum FaceTool
        {
            None,
            PushPull,
            ExtrudeFace,
            Place,
            Hole,
        }

        // What a select in the sketch does: draw one of these, or erase what it's on.
        enum SketchTool
        {
            Line,
            Rectangle,
            CenterRectangle,
            Circle,
            Polygon,
            Erase,
        }

        // The hand takes a part when the pinch is this close to its bounds, in meters.
        const float k_GrabReach = 0.04f;
        // The pinch point moving farther than this in one frame is the tracker jumping, not the hand
        // (see PaintDemo): that frame's motion is ignored rather than throwing the part.
        const float k_JumpDistance = 0.06f;
        const float k_MaxHandSpeed = 3f;
        // The properties panel: on the ring's left, below it.
        const float k_PanelDistance = 0.85f;
        const float k_PanelYaw = -52f;
        const float k_PanelPitch = -26f;
        // Sketching: a new point this close (mm) to an existing one lands on it.
        const float k_SnapReachMm = 6f;
        const float k_ExtrudeMm = 10f;
        // A pointer farther than this along its ray doesn't draw.
        const float k_MaxPointerMetres = 3f;
        // Letting go this far (mm) from where the pinch placed the origin finishes the entity there
        // (press, drag, release); nearer, the origin stays placed for a second click.
        const float k_DragFinishMm = 8f;
        // How long a drag waits for a lost hand, after Core's own quarter second, in seconds.
        const float k_LostGraceSeconds = 0.5f;
        // A hand back this long without pinching has let go.
        const float k_BackOpenSeconds = 0.15f;

        const string k_PartBar = "Part";
        const string k_SketchBar = "Sketch";
        const string k_DepthBar = "Depth";
        const string k_PickBar = "Pick";
        const string k_MergeBar = "Merge";
        const string k_ShellBar = "Shell";
        const string k_HoleBar = "Hole";
        const string k_PluginBar = "Plugins";
        const float k_HoleStepMm = 0.5f;
        // Shell's first wall, its steps and limits, and the most Extrude or Cut goes, in mm.
        const float k_WallMm = 2f;
        const float k_WallStepMm = 0.5f;
        const float k_MinWallMm = 0.5f;
        const float k_MaxWallMm = 50f;
        const float k_MaxDepthMm = 300f;

        [SerializeField] GameObject m_BenchPrefab;
        [SerializeField] Material m_PartMaterial;
        [SerializeField] Material m_LineMaterial;
        [SerializeField] Material m_GridMaterial;

        // Core's placer, which puts the bench on a table on the phone; null on the Quest, where the
        // input finds the table (WorkshopInput.TryFindBenchSpot).
        AnchorPlacer m_Placer;
        Transform m_Bench;
        Transform m_PartsRoot;
        CadDocument m_Document;
        SelectionView m_Selection;
        ToolRing m_Ring;
        Mode m_Mode;

        // Moving a part with the hand.
        CadPart m_Dragged;
        Vector3 m_DragStartHandMm;
        Vector3 m_DragStartPartMm;
        Vector3 m_LastHand;
        readonly OneEuroFilter m_Smoothing = new(2f, 1.5f);
        bool m_WasTracking;

        // Sketching.
        SketchView m_SketchView;
        GameObject m_SketchPlane;
        SketchTool m_Tool = SketchTool.Rectangle;
        int m_PolygonSides = SketchEntity.DefaultSides;
        // Erase: the entity under the pointer, or -1.
        int m_EraseIndex = -1;
        // Extrude and Cut's depth, chosen before they're made: previews of the new parts (Extrude), or
        // the cut parts' data before the preview cut them (Cut); the depth follows a drag along the
        // sketch's normal through m_DepthAnchorMm, or the dial.
        bool m_DepthStage;
        // Picking areas and faces; Next moves on to the depth.
        bool m_Picking;
        // Merge: the selected part, and the parts tapped to join it.
        bool m_MergeStage;
        // Model upload to aldebaran.ink: in flight, failed (Retry), rate-limited until.
        bool m_ModelUploading;
        // The Open window: saves listed a page at a time.
        const int k_SavesPerPage = 5;
        RectTransform m_OpenWindow;
        TMP_Text m_OpenTitle;
        readonly List<(M3Button open, M3Button delete)> m_SaveRows = new();
        M3Button m_SavesPrev;
        M3Button m_SavesNext;
        List<CadDocument.SaveInfo> m_Saves = new();
        int m_SavesPage;
        string m_DeleteArmed;
        float m_DeleteArmedUntil;
        bool m_ModelUploadFailed;
        float m_ModelRetryAt;
        CadPart m_MergeTarget;
        readonly List<CadPart> m_MergePicks = new();
        bool m_DepthCut;
        bool m_ThroughAll;
        float m_DepthMm;
        float m_LastExtrudeMm = k_ExtrudeMm;
        float m_LastCutMm = k_ExtrudeMm;
        Vector3 m_DepthAnchorMm;
        bool m_DepthDragging;
        bool m_DepthHasGrab;
        bool m_DepthMoved;
        float m_DepthGrabAlong;
        float m_DepthGrabMm;
        readonly List<CadPart> m_Previews = new();
        readonly Dictionary<CadPart, PartData> m_CutOriginals = new();
        // Faces: outlines of the one under the pointer and the chosen ones (FaceHighlights).
        FaceHighlights m_Faces;
        // Shell, chosen before it's made: the part shows hollowed as it would be; the dial or
        // Thinner/Thicker set the wall, and selecting a face opens or closes it.
        bool m_ShellStage;
        CadPart m_ShellPart;
        PartData m_ShellOriginal;
        float m_ShellWallMm = k_WallMm;
        int m_ShellOpen;
        bool m_ShellValid;
        // The face tool on, if any. Push/pull: selecting a part's face and dragging moves just that
        // face. Extrude face: selecting a face grows a new part out of it (with a depth, as Extrude).
        // Place: selecting a surface stands the selected part on it. Hole: selecting a surface drills
        // a hole m_HoleMm across straight through that part.
        FaceTool m_FaceTool;
        float m_HoleMm = 5f;
        // The surface point under the pointer for Place and Hole, snapped (WorkshopMath.FacePlane),
        // and the part it's on (null: the bench).
        bool m_HasSurface;
        CadPart m_SurfacePart;
        Vector3 m_SurfaceMm;
        Vector3 m_SurfaceNormal;
        // What Extrude or Cut will make: the sketch's closed shapes (indices into m_StageProfiles) and,
        // for Extrude, faces of parts, picked by pointing; and what the pointer is on to pick or drop.
        List<SketchProfile> m_StageProfiles = new();
        readonly HashSet<int> m_DepthProfiles = new();
        readonly List<(CadPart part, PartFace face)> m_DepthFaces = new();
        Vector3 m_DepthNormal;
        int m_HoverProfile = -1;
        bool m_HoverStageFace;
        CadPart m_HoverStagePart;
        PartFace m_HoverStageFaceKind;
        // What the select in progress began on, picked or dropped if it's let go without dragging.
        int m_PressProfile = -1;
        bool m_PressHasFace;
        CadPart m_PressPart;
        PartFace m_PressFace;
        bool m_PressPicked;
        // The depth's arrow's label.
        TextMeshPro m_DepthText;
        bool m_FaceDrag;
        bool m_FaceHasGrab;
        CadPart m_FacePart;
        PartData m_FaceStart;
        PartFace m_Face;
        Vector3 m_FaceAnchorMm;
        Vector3 m_FaceNormal;
        float m_FaceGrabAlong;
        // What the pointer is on, found each frame for the highlights.
        bool m_HasHoverFace;
        CadPart m_HoverPart;
        PartFace m_HoverFace;
        // Every device's pointing, selecting, buttons and dial (WorkshopInput).
        WorkshopInput m_Input;
        // The dial (a stick, the mouse wheel) changes the selected part's active field, as one undo
        // step per turn; left and right turn it.
        Field m_DialField;
        readonly DialStepper m_DialY = new();
        readonly DialStepper m_DialX = new();
        bool m_DialOpen;
        float m_DialLastStep;
        readonly Dictionary<Field, TMP_Text> m_FieldLabels = new();
        Field m_TurnField;
        // The bench's own anchor, when the input placed it rather than Core's placer.
        GameObject m_OwnAnchor;
        // The pointer the Workshop follows: the one that began the select in progress, or else the
        // one the user last used (WorkshopInput.PrimaryHand).
        Hand m_Hand = Hand.Right;
        // Drawing, like a mouse: the first click places the entity's origin (a line's start, a
        // rectangle's corner, a circle's centre) and the next finishes it; or press, drag and let go.
        bool m_HasOrigin;
        Vector2 m_Origin;
        Vector2 m_Cursor;
        bool m_CursorOnPoint;
        bool m_HasCursor;
        bool m_SketchPinch;
        bool m_PinchFinished;
        // Choosing where the sketch goes: the next pinch on the bench or a part's face puts the
        // sketch's plane there, with its origin where the pinch was (snapped).
        bool m_PickingPlane;
        bool m_HasCandidate;
        SketchPlane m_Candidate;
        string m_CandidateName;
        // A drag whose hand was lost, held in case it comes back pinched (EndSelect).
        bool m_InGrace;
        float m_GraceUntil;
        float m_TrackedSince;
        // Moving a part by pointing at it: along a level plane at the part's base.
        bool m_RayDrag;
        // The selected part's handles (PartHandles), and dragging one: by touching it (following the
        // grip point) or by pointing at it (following where the ray comes nearest its line).
        PartHandles m_Handles;
        bool m_HandleDrag;
        HandleKind m_HandleKind;
        CadPart m_HandlePart;
        PartData m_HandleStart;
        Vector3 m_HandleGrabMm;
        bool m_HandleByTouch;
        // Until the bench is down: what to do, and where it would go.
        BenchGuide m_Guide;
        int m_ClosedProfiles;

        RectTransform m_Panel;
        TMP_Text m_Hint;
        TMP_Text m_SessionText;
        readonly PluginStore m_PluginStore = new PluginStore();
        readonly Dictionary<string, LuaPlugin> m_LoadedPlugins = new Dictionary<string, LuaPlugin>();
        TouchScreenKeyboard m_Keyboard;
        bool m_RemovingPlugins;
        bool m_Installing;
        TMP_Text m_SelectedText;
        string m_Message;
        float m_MessageUntil;
        readonly List<(Field field, TMP_Text value, M3Button minus, M3Button plus)> m_FieldViews = new();
        bool m_Dirty = true;

        class Field
        {
            public string Label;
            public Func<PartData, float> Get;
            public Func<PartData, float, PartData> Set;
            public Func<float, float> Snap;
            public Func<float> Step;
        }

        // What the pointers' rays are drawn with, for a device's input to use.
        public Material LineMaterial => m_LineMaterial;

        // On the phone (and in the editor), in Core.
        public override void OnDemoEnter(CoreServices core) =>
            Begin(WorkshopInput.Create(core, transform, m_LineMaterial), core.Placer);

        public override void OnDemoExit(CoreServices core) => End();

        // Starts the Workshop with a device's input, and Core's placer on the phone (null where the
        // input finds tables itself). The Quest's host calls this directly, as it has no Core.
        public void Begin(WorkshopInput input, AnchorPlacer placer)
        {
            m_Input = input;
            m_Placer = placer;
            if (m_Placer != null)
            {
                m_Placer.ObjectPrefab = m_BenchPrefab;
                m_Placer.Placed += OnPlaced;
            }
            var head = input.Head;

            // The parts live here until the bench is placed, and while it's being moved.
            m_PartsRoot = new GameObject("Workshop Parts").transform;
            m_PartsRoot.SetParent(transform, false);
            m_PartsRoot.gameObject.SetActive(false);

            m_Document = gameObject.AddComponent<CadDocument>();
            m_Document.Init(m_PartsRoot, m_PartMaterial);
            if (m_Document.LoadFromFile(CadDocument.k_AutosaveFile, undoable: false))
                Debug.Log($"[Workshop] Restored {m_Document.Parts.Count} parts from the autosave");
            m_Document.Changed += () => m_Dirty = true;

            m_Selection = new GameObject("Selection").AddComponent<SelectionView>();
            m_Selection.transform.SetParent(transform, false);
            m_Selection.Init(head, m_LineMaterial);

            m_SketchView = new GameObject("Sketch").AddComponent<SketchView>();
            m_SketchView.transform.SetParent(m_PartsRoot, false);
            m_SketchView.Init(head, m_LineMaterial);
            // A grid on the plane being sketched on, when that's a part's top rather than the bench.
            m_SketchPlane = WorkshopBench.BuildPlate(m_PartsRoot, m_GridMaterial);
            m_SketchPlane.name = "Sketch Plane";
            m_SketchPlane.SetActive(false);

            m_Handles = new GameObject("Part Handles").AddComponent<PartHandles>();
            m_Handles.transform.SetParent(m_PartsRoot, false);
            m_Handles.Init(m_LineMaterial);

            m_Faces = new GameObject("Face Highlights").AddComponent<FaceHighlights>();
            m_Faces.transform.SetParent(m_PartsRoot, false);
            m_Faces.Init(m_LineMaterial, m_GridMaterial);

            m_DepthText = new GameObject("Depth Label").AddComponent<TextMeshPro>();
            m_DepthText.transform.SetParent(transform, false);
            m_DepthText.alignment = TextAlignmentOptions.Center;
            m_DepthText.textWrappingMode = TextWrappingModes.NoWrap;
            m_DepthText.fontStyle = FontStyles.Bold;
            m_DepthText.fontSize = 10f;
            m_DepthText.color = Color.white;
            m_DepthText.rectTransform.sizeDelta = new Vector2(30f, 3f);
            m_DepthText.gameObject.SetActive(false);

            m_Guide = new GameObject("Bench Guide").AddComponent<BenchGuide>();
            m_Guide.transform.SetParent(transform, false);
            m_Guide.Init(head, m_LineMaterial, m_GridMaterial);

            m_Input.Handler = this;

            m_Ring = new GameObject("Tool Ring").AddComponent<ToolRing>();
            m_Ring.transform.SetParent(transform, false);
            m_Ring.Init(head, m_GridMaterial);
            BuildBars();
            LoadPlugins();
            BuildPluginBar();
            m_Ring.Show(k_PartBar);

            BuildPanel();
            m_Ring.Attach(m_Panel, k_PanelYaw, k_PanelPitch, k_PanelDistance);
            BuildOpenWindow();
            m_Ring.Attach(m_OpenWindow, 0f, 14f, k_PanelDistance);
            Debug.Log("[Workshop] Ready: look at a table and pinch to place the workbench");
        }

        public void End()
        {
            if (m_Input == null)
                return;
            if (m_Placer != null)
                m_Placer.Placed -= OnPlaced;
            // Core's pointer goes back to the gaze for the next scene.
            EndDialChange();
            if (m_DepthStage)
                EndDepth();
            CancelShell();
            m_Guide.Hide();
            Autosave();
            m_Input.Release();
            Debug.Log($"[Workshop] Leaving with {m_Document.Parts.Count} parts and {m_Document.Sketch.Count} sketch entities");
            // The bench is a placed object, which DemoManager removes; the parts under it go with it.
        }

        // ---------- the bench ----------

        void OnPlaced(GameObject placed)
        {
            // Placer lifts objects by half their height; the bench lies flat on the surface.
            placed.transform.localPosition = Vector3.zero;
            m_Bench = placed.transform;
            if (m_Placer != null)
                m_Placer.ObjectPrefab = null;
            WorkshopBench.BuildPlate(m_Bench, m_GridMaterial);
            // The bench's +Z faces the user; turned half a turn, a part's front (-Z) faces them.
            m_PartsRoot.SetParent(m_Bench, false);
            m_PartsRoot.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, 180f, 0f));
            m_PartsRoot.localScale = Vector3.one;
            m_PartsRoot.gameObject.SetActive(true);
            Debug.Log($"[Workshop] Bench placed {Vector3.Distance(m_Input.Head.position, m_Bench.position):F2} m away");
            m_Dirty = true;
        }

        void MoveBench()
        {
            if (m_Bench == null)
                return;
            FinishPinch();
            ExitSketch();
            CancelShell();
            SetFaceTool(FaceTool.None);
            m_PartsRoot.SetParent(transform, true);
            m_PartsRoot.gameObject.SetActive(false);
            if (m_OwnAnchor != null)
                Destroy(m_OwnAnchor);
            m_OwnAnchor = null;
            m_Bench = null;
            if (m_Placer != null)
            {
                m_Placer.RemoveAll();
                m_Placer.ObjectPrefab = m_BenchPrefab;
            }
            Debug.Log("[Workshop] Bench taken down to move it");
            m_Dirty = true;
        }

        // ---------- pinches ----------

        // Buttons (the ring's tools, the panel's -/+) under the pointer (the hand's ray, or the gaze
        // without a hand) are clicked before this is asked. With the bench down, in the part studio: a
        // pinch with the fingers at a part takes it in the hand, a pinch pointing at a part selects it
        // and slides it while held, and a pinch at nothing clears the selection. In a sketch: a pinch
        // places the next entity's origin, or finishes the one being drawn. Before the bench is down,
        // pinches go on to Core's Placer.
        public bool TryBeginSelect(Hand hand, GameObject gazeTarget)
        {
            // A second pointer doesn't take over a select the first is in the middle of.
            if (hand != m_Hand && (m_Dragged != null || m_SketchPinch || m_InGrace || m_HandleDrag || m_DepthDragging || m_FaceDrag))
                return false;
            m_Hand = hand;
            if (m_Bench == null)
                return m_Input.TryFindBenchSpot(PointerRay(), out var spot) && PlaceOwnBench(spot);
            EndDialChange();
            if (m_InGrace)
            {
                // The hand came back pinched: carry on with what it was doing.
                m_InGrace = false;
                m_Input.SetPressed(hand, true);
                Debug.Log("[Workshop] Hand back, still pinched: carrying on");
                return true;
            }
            if (gazeTarget != null && gazeTarget.GetComponentInParent<Canvas>() != null)
                return false;
            if (m_Input.IsGrab(hand))
                return TryGrabPart(hand, gazeTarget);
            if (m_MergeStage)
                return MergeClick(gazeTarget);

            if (m_DepthStage)
                return BeginDepthDrag();
            if (m_ShellStage)
                return ShellClick();
            if (m_FaceTool != FaceTool.None && m_Mode == Mode.Part && FaceToolClick())
                return true;

            if (m_Mode == Mode.Sketch)
                return m_PickingPlane ? PickPlaneClick() : SketchClick();

            if (TryBeginHandleDrag(hand, gazeTarget))
                return true;

            // With a grab button, select only selects.
            var grabButton = m_Input.HasGrabButton(hand);
            if (!grabButton && m_Input.TryGetGrip(hand, out var grip))
            {
                var near = NearestPart(grip, k_GrabReach);
                if (near != null)
                {
                    BeginDrag(near, grip);
                    return true;
                }
            }

            var looked = gazeTarget != null ? gazeTarget.GetComponentInParent<CadPart>() : null;
            if (looked != null)
            {
                m_Document.Select(looked);
                Debug.Log($"[Workshop] Selected {looked.name}");
                if (!grabButton)
                    BeginRayDrag(looked);
                return true;
            }

            if (m_Document.Selected != null)
            {
                m_Document.Select(null);
                return true;
            }
            return false;
        }

        // Grip: moves the part touched or aimed at.
        bool TryGrabPart(Hand hand, GameObject gazeTarget)
        {
            if (m_Mode != Mode.Part || m_DepthStage || m_ShellStage || m_MergeStage || m_FaceTool != FaceTool.None)
                return false;
            if (m_Input.TryGetGrip(hand, out var grip))
            {
                var near = NearestPart(grip, k_GrabReach);
                if (near != null)
                {
                    BeginDrag(near, grip);
                    return true;
                }
            }
            var looked = gazeTarget != null ? gazeTarget.GetComponentInParent<CadPart>() : null;
            if (looked == null)
                return false;
            m_Document.Select(looked);
            BeginRayDrag(looked);
            return true;
        }

        // The fingers opened or the hand was lost. Opened: a part being moved stays where it got to,
        // and a shape being dragged out ends where the pointer last was. Lost, in the middle of a drag:
        // that's held for k_LostGraceSeconds, in case the hand comes back still pinched (Core sees
        // that as a new pinch, which carries the drag on), since the tracker often drops a hand for a
        // moment, especially near the camera's edges.
        public void EndSelect(Hand hand, bool lost)
        {
            if (m_DepthDragging)
            {
                // A select that didn't drag, on a shape picked already, drops it, as a click would.
                m_DepthDragging = false;
                m_Input.SetPressed(hand, false);
                if (!m_DepthMoved && !lost && !m_PressPicked)
                    DropPress();
                return;
            }
            if (lost && (m_Dragged != null || m_SketchPinch))
            {
                m_InGrace = true;
                m_GraceUntil = Time.unscaledTime + k_LostGraceSeconds;
                Debug.Log("[Workshop] Hand lost mid-drag: holding on in case it comes back pinched");
                return;
            }
            FinishPinch();
        }

        // Ends the pinch now, whatever it was doing.
        void FinishPinch()
        {
            m_InGrace = false;
            m_DepthDragging = false;
            SketchRelease();
            EndHandleDrag();
            EndFaceDrag();
            m_Input.SetPressed(m_Hand, false);
            if (m_Dragged == null)
                return;
            var part = m_Dragged;
            m_Dragged = null;
            m_RayDrag = false;
            m_Selection.Dragging = false;
            m_Document.EndChange();
            var p = part.Data.positionMm;
            Debug.Log($"[Workshop] Moved {part.name} to x {CadUnits.Mm(p.x)}, z {CadUnits.Mm(p.z)} mm");
        }

        void BeginDrag(CadPart part, Vector3 hand)
        {
            EndDialChange();
            m_Input.SetPressed(m_Hand, true);
            m_Document.Select(part);
            m_Document.BeginChange();
            m_Dragged = part;
            m_Selection.Dragging = true;
            m_Smoothing.Reset();
            var smoothed = m_Smoothing.Filter(hand, Time.unscaledTimeAsDouble);
            m_LastHand = smoothed;
            m_DragStartHandMm = ToBenchMm(smoothed);
            m_DragStartPartMm = part.Data.positionMm;
        }

        // Pointing at a part and pinching: it follows where the ray meets a level plane through its
        // base, like dragging with a mouse.
        void BeginRayDrag(CadPart part)
        {
            if (!RayToBenchMm(PointerRay(), part.Data.positionMm.y, out var hit, out _))
                return;
            EndDialChange();
            m_Document.BeginChange();
            m_Dragged = part;
            m_RayDrag = true;
            m_Selection.Dragging = true;
            m_Input.SetPressed(m_Hand, true);
            m_DragStartHandMm = hit;
            m_DragStartPartMm = part.Data.positionMm;
        }

        void UpdateDrag(bool tracking)
        {
            if (m_Dragged != null && m_RayDrag)
            {
                if (RayToBenchMm(PointerRay(), m_DragStartPartMm.y, out var hit, out _))
                {
                    var moved = WorkshopMath.DragTarget(m_DragStartPartMm, m_DragStartHandMm, hit);
                    var current = m_Dragged.Data;
                    if (current.positionMm != moved)
                    {
                        current.positionMm = moved;
                        m_Document.ModifyLive(m_Dragged, current);
                    }
                }
                return;
            }
            if (m_Dragged == null || !tracking || !m_Input.TryGetGrip(m_Hand, out var grip))
                return;
            var hand = m_Smoothing.Filter(grip, Time.unscaledTimeAsDouble);
            var jump = Vector3.Distance(hand, m_LastHand);
            if (jump > Mathf.Max(k_JumpDistance, k_MaxHandSpeed * Time.unscaledDeltaTime))
            {
                // Absorb the jump: the part carries on from where it is.
                m_DragStartHandMm += ToBenchMm(hand) - ToBenchMm(m_LastHand);
                Debug.Log($"[Workshop] Ignored a {jump * 100f:F0} cm jump of the hand");
            }
            m_LastHand = hand;

            var target = WorkshopMath.DragTarget(m_DragStartPartMm, m_DragStartHandMm, ToBenchMm(hand));
            var data = m_Dragged.Data;
            if (data.positionMm != target)
            {
                data.positionMm = target;
                m_Document.ModifyLive(m_Dragged, data);
            }
        }

        Vector3 ToBenchMm(Vector3 world) => m_PartsRoot.InverseTransformPoint(world) * CadUnits.MmPerMetre;

        CadPart NearestPart(Vector3 point, float reach)
        {
            CadPart best = null;
            var bestDistance = reach * reach;
            foreach (var part in m_Document.Parts)
            {
                var d = part.GetComponent<Renderer>().bounds.SqrDistance(point);
                if (d <= bestDistance)
                {
                    best = part;
                    bestDistance = d;
                }
            }
            return best;
        }

        // ---------- sketching ----------

        // Into the sketch. An empty sketch starts by asking where it goes (PickPlane); one with
        // something drawn carries on on its plane.
        void EnterSketch()
        {
            if (m_Bench == null)
            {
                Show($"Put the workbench down first: point at a table and {m_Input.SelectVerb}.");
                return;
            }
            if (m_Mode == Mode.Sketch)
                return;
            FinishPinch();
            SetFaceTool(FaceTool.None);
            m_Mode = Mode.Sketch;
            m_Document.Select(null);
            CancelEntity();
            m_Ring.Show(k_SketchBar);
            if (m_Document.Sketch.Count == 0)
            {
                m_PickingPlane = true;
                Debug.Log("[Workshop] Sketch: choosing its plane");
            }
            else
            {
                Show("Carrying on with the sketch already started. Clear it to sketch somewhere else.", 5f);
                Debug.Log($"[Workshop] Sketch: carrying on with {m_Document.Sketch.Count} entities");
            }
            m_Dirty = true;
        }

        // The ring's Origin tool: choose the sketch's plane and origin again.
        void PickPlane()
        {
            if (m_Document.Sketch.Count > 0)
            {
                Show("Clear the sketch first to put it somewhere else: what's drawn stays where it is.");
                return;
            }
            CancelEntity();
            m_PickingPlane = true;
            m_Dirty = true;
        }

        bool PickPlaneClick()
        {
            if (!m_HasCandidate)
                return false;
            m_PickingPlane = false;
            m_HasCandidate = false;
            m_Document.SetSketchPlane(m_Candidate);
            var o = m_Candidate.originMm;
            Debug.Log($"[Workshop] Sketching on {m_CandidateName}, origin at {CadUnits.Mm(o.x)}, {CadUnits.Mm(o.y)}, {CadUnits.Mm(o.z)} mm");
            Show($"Sketching on {m_CandidateName}. Positions are measured from the origin you placed.", 5f);
            m_Input.SetPressed(m_Hand, true);
            m_Dirty = true;
            return true;
        }

        // Where the sketch would go if pinched now: the nearer of the bench and a part's face along
        // the pointer, with the origin snapped (to the grid on the bench, to grid steps from the face's
        // middle on a part).
        bool TryPickPlane(Ray ray, out SketchPlane plane, out float distance, out string name)
        {
            plane = SketchPlane.Bench;
            name = "the bench";
            distance = float.MaxValue;
            var found = false;
            if (RayToBenchMm(ray, 0f, out var benchHit, out var benchDistance))
            {
                found = true;
                distance = benchDistance;
                plane.originMm = new Vector3(CadSnap.Length(benchHit.x), 0f, CadSnap.Length(benchHit.z));
            }
            foreach (var part in m_Document.Parts)
            {
                var collider = part.GetComponent<Collider>();
                if (collider == null || !collider.Raycast(ray, out var hit, k_MaxPointerMetres) || hit.distance >= distance)
                    continue;
                var normal = m_PartsRoot.InverseTransformDirection(hit.normal);
                plane = WorkshopMath.FacePlane(part.Data, ToBenchMm(hit.point), normal);
                name = $"the {WorkshopMath.FaceName(part.Data, normal)} of {part.name}";
                distance = hit.distance;
                found = true;
            }
            return found;
        }

        void UpdatePick()
        {
            m_HasCandidate = TryPickPlane(PointerRay(), out m_Candidate, out var distance, out m_CandidateName);
            m_Input.SetRayEnd(m_Hand, m_HasCandidate ? distance : null);
            m_SketchView.SetPreview(null);
            if (!m_HasCandidate)
            {
                m_SketchView.SetCursor(null, false, null);
                m_SketchView.SetOrigin(null);
                m_SketchPlane.SetActive(false);
                return;
            }
            m_SketchView.SetPlane(m_Candidate);
            m_SketchView.SetOrigin(Vector2.zero);
            m_SketchView.SetCursor(Vector2.zero, true, m_CandidateName);
            ShowPlanePlate(m_Candidate);
        }

        // A grid on the sketch's plane, around its origin, unless that's the bench, which has its own.
        void ShowPlanePlate(SketchPlane plane)
        {
            var show = !plane.IsBench;
            m_SketchPlane.SetActive(show);
            if (!show)
                return;
            const float sizeMm = 120f;
            var t = m_SketchPlane.transform;
            t.SetLocalPositionAndRotation((plane.originMm + plane.Normal * 0.5f) * CadUnits.MetresPerMm,
                plane.Rotation * Quaternion.Euler(90f, 0f, 0f));
            t.localScale = Vector3.one * sizeMm * CadUnits.MetresPerMm;
            var material = m_SketchPlane.GetComponent<Renderer>().sharedMaterial;
            if (material != null)
                material.mainTextureScale = Vector2.one * (sizeMm / 50f);
        }

        void ExitSketch()
        {
            if (m_DepthStage)
                EndDepth();
            if (m_Mode != Mode.Sketch)
                return;
            CancelEntity();
            m_PickingPlane = false;
            m_HasCandidate = false;
            m_Mode = Mode.Part;
            m_SketchView.SetCursor(null, false, null);
            m_Input.SetRayEnd(m_Hand, null);
            m_Ring.Show(k_PartBar);
            m_Dirty = true;
        }

        // Picking Polygon again while it's the tool changes its number of sides, 3 to 8.
        void PickTool(SketchTool tool)
        {
            CancelEntity();
            if (tool == SketchTool.Polygon && m_Tool == SketchTool.Polygon)
            {
                m_PolygonSides = m_PolygonSides >= 8 ? 3 : m_PolygonSides + 1;
                Show($"{SketchEntity.PolygonName(m_PolygonSides)}: {m_PolygonSides} sides. Tap Polygon again to change.", 3f);
            }
            m_Tool = tool;
            m_Dirty = true;
        }

        // The entity the current tool draws from its origin to the cursor.
        SketchEntity MakeEntity(Vector2 origin, Vector2 cursor) => m_Tool switch
        {
            SketchTool.Line => new SketchEntity(SketchKind.Line, origin, cursor),
            SketchTool.CenterRectangle => SketchEntity.CenterRectangle(origin, cursor),
            SketchTool.Circle => new SketchEntity(SketchKind.Circle, origin, cursor),
            SketchTool.Polygon => new SketchEntity(SketchKind.Polygon, origin, cursor, m_PolygonSides),
            _ => new SketchEntity(SketchKind.Rectangle, origin, cursor),
        };

        // Drops the entity being drawn, if any.
        void CancelEntity()
        {
            m_HasOrigin = false;
            m_SketchPinch = false;
            m_SketchView.SetPreview(null);
            m_SketchView.SetOrigin(null);
        }

        // The pointer's ray: the hand's while it's tracked, else the gaze.
        Ray PointerRay() => m_Input.TryGetRay(m_Hand, out var ray) ? ray : new Ray(m_Input.Head.position, m_Input.Head.forward);

        // Where a ray meets the level plane heightMm above the bench, in bench mm, and how far along
        // the ray that is in meters.
        bool RayToBenchMm(Ray ray, float heightMm, out Vector3 mm, out float distance)
        {
            mm = default;
            distance = 0f;
            var origin = m_PartsRoot.InverseTransformPoint(ray.origin);
            var direction = m_PartsRoot.InverseTransformDirection(ray.direction);
            if (!WorkshopMath.RayToPlane(origin, direction, heightMm * CadUnits.MetresPerMm, k_MaxPointerMetres, out var t))
                return false;
            mm = (origin + direction * t) * CadUnits.MmPerMetre;
            distance = t;
            return true;
        }

        // Where a ray meets the sketch's plane, in sketch mm, and how far along it in meters. The
        // sketch view sits in the plane's frame, so the plane there is y = 0.
        bool RayToSketch(Ray ray, out Vector2 mm, out float distance)
        {
            mm = default;
            var frame = m_SketchView.transform;
            var origin = frame.InverseTransformPoint(ray.origin);
            var direction = frame.InverseTransformDirection(ray.direction);
            if (!WorkshopMath.RayToPlane(origin, direction, 0f, k_MaxPointerMetres, out distance))
                return false;
            var hit = origin + direction * distance;
            mm = new Vector2(hit.x, hit.z) * CadUnits.MmPerMetre;
            return true;
        }

        // Whether a hand (or controller) is there to grab with.
        bool HandTracking() => m_Input.TryGetGrip(m_Hand, out _);

        // A pinch in the sketch, like a mouse's left button going down: places the origin, or
        // finishes the entity at the cursor.
        bool SketchClick()
        {
            if (!m_HasCursor)
                return false;
            if (m_Tool == SketchTool.Erase)
            {
                if (m_EraseIndex >= 0)
                {
                    Debug.Log($"[Workshop] Erased a {m_Document.Sketch[m_EraseIndex].kind.ToString().ToLowerInvariant()}");
                    m_Document.RemoveSketch(m_EraseIndex);
                    m_EraseIndex = -1;
                    m_Input.Haptic(m_Hand, 0.4f, 0.03f);
                }
                return true;
            }
            m_SketchPinch = true;
            m_Input.SetPressed(m_Hand, true);
            if (!m_HasOrigin)
            {
                m_HasOrigin = true;
                m_Origin = m_Cursor;
                m_PinchFinished = false;
                Debug.Log($"[Workshop] {m_Tool} origin at {CadUnits.Mm(m_Origin.x)}, {CadUnits.Mm(m_Origin.y)} mm");
            }
            else
            {
                FinishEntity();
                m_PinchFinished = true;
            }
            return true;
        }

        // The button coming up: after a drag, finishes the entity where it was let go.
        void SketchRelease()
        {
            if (!m_SketchPinch)
                return;
            m_SketchPinch = false;
            if (!m_PinchFinished && m_HasOrigin && Vector2.Distance(m_Cursor, m_Origin) >= k_DragFinishMm)
                FinishEntity();
        }

        // Adds the entity from the origin to the cursor. Lines chain: the next starts where this one
        // ended, until one ends on an existing point (such as closing a loop) or the start is clicked
        // again. Clicking the origin itself stops without drawing.
        void FinishEntity()
        {
            var entity = MakeEntity(m_Origin, m_Cursor);
            m_SketchView.SetPreview(null);
            if (entity.IsDegenerate)
            {
                CancelEntity();
                return;
            }
            m_Document.AddSketch(entity);
            Debug.Log($"[Workshop] Drew a {m_Tool.ToString().ToLowerInvariant()}, {entity.Describe()}; {m_Document.Sketch.Count} in the sketch");
            if (m_Tool == SketchTool.Line && !m_CursorOnPoint)
            {
                m_Origin = m_Cursor;
                m_PinchFinished = true;
            }
            else
            {
                m_HasOrigin = false;
            }
        }

        void UpdateSketch()
        {
            if (m_Mode != Mode.Sketch || m_Bench == null)
                return;
            if (m_DepthStage)
            {
                m_SketchView.SetCursor(null, false, null);
                m_SketchView.SetPreview(null);
                m_Input.SetRayEnd(m_Hand, null);
                return;
            }
            if (m_PickingPlane)
            {
                UpdatePick();
                return;
            }
            m_HasCursor = RayToSketch(PointerRay(), out var hit, out var distance);
            // The ray ends on the sketch, unless it's on a button nearer.
            var target = m_Input.Target(m_Hand);
            var onUi = target != null && target.GetComponentInParent<Canvas>() != null &&
                       (!m_HasCursor || m_Input.TargetDistance(m_Hand) < distance);
            m_Input.SetRayEnd(m_Hand, m_HasCursor && !onUi ? distance : null);
            if (!m_HasCursor)
            {
                m_SketchView.SetCursor(null, false, null);
                m_SketchView.SetPreview(null);
                return;
            }

            if (m_Tool == SketchTool.Erase)
            {
                // What's under the pointer lights up, to be erased.
                m_Cursor = hit;
                m_EraseIndex = SketchMath.Nearest(m_Document.Sketch, hit, k_SnapReachMm);
                var under = m_EraseIndex >= 0 ? m_Document.Sketch[m_EraseIndex] : (SketchEntity?)null;
                m_SketchView.SetOrigin(null);
                m_SketchView.SetPreview(under);
                m_SketchView.SetCursor(hit, under.HasValue, under.HasValue ? $"Erase {under.Value.kind.ToString().ToLowerInvariant()}" : null);
                return;
            }
            m_Cursor = SketchMath.Snap(hit, m_Document.Sketch, k_SnapReachMm, out m_CursorOnPoint);
            m_SketchView.SetOrigin(m_HasOrigin ? m_Origin : null);
            string label;
            if (m_HasOrigin)
            {
                var entity = MakeEntity(m_Origin, m_Cursor);
                m_SketchView.SetPreview(entity);
                label = entity.Describe();
            }
            else
            {
                m_SketchView.SetPreview(null);
                label = $"{CadUnits.Mm(m_Cursor.x)}, {CadUnits.Mm(m_Cursor.y)}";
            }
            m_SketchView.SetCursor(m_Cursor, m_CursorOnPoint, label);
        }

        // ---------- extrude and cut: pick, then a depth ----------

        // Extrude and Cut ask what and how far first. Pick the sketch's closed shapes (and, for
        // Extrude, faces of parts) by pointing inside them and selecting; select a picked one again
        // (without dragging) to drop it. The picked ones are outlined green and show as they'd be made
        // (new parts, or the parts cut), with an arrow and label for the depth. The depth follows a
        // drag (from anywhere, or straight on from picking a shape: press on it and pull) or the dial,
        // in grid steps. Done, Confirm or the same tool again makes it, as one undo step;
        // Cancel goes back. Shapes not picked stay in the sketch. Cut starts through everything;
        // giving it a depth makes a pocket that deep.
        void Extrude() => StartDepth(cut: false);

        void Cut() => StartDepth(cut: true);

        int PickCount => m_DepthProfiles.Count + m_DepthFaces.Count;

        void StartDepth(bool cut)
        {
            if (m_DepthStage)
            {
                if (m_DepthCut == cut)
                {
                    CommitDepth();
                    return;
                }
                EndDepth();
            }
            if (m_Bench == null)
            {
                Show($"Put the workbench down first: point at a table and {m_Input.SelectVerb}.");
                return;
            }
            var profiles = SketchMath.Profiles(m_Document.Sketch);
            if (profiles.Count == 0)
            {
                // Cut needs a sketched shape; Extrude can use a face.
                if (cut && m_Mode == Mode.Part && m_Document.Parts.Count > 0)
                {
                    EnterSketch();
                    Show("Cut needs a shape: point at a part's face to sketch on, draw it, then tap Cut.", 6f);
                    return;
                }
                if (!cut && m_Mode == Mode.Part && m_Document.Parts.Count > 0)
                {
                    SetFaceTool(FaceTool.ExtrudeFace);
                    return;
                }
                Show("Draw a closed shape first: a rectangle, a circle, a polygon, or lines that join up into a loop.");
                return;
            }
            if (cut && m_Document.PlanCut(null, out _).Count == 0)
            {
                Show("Nothing to cut: draw the shape over a part.");
                return;
            }
            BeginStage(cut, profiles);
            AfterPickChange();
            Debug.Log($"[Workshop] {(cut ? "Cut" : "Extrude")}: picking from {profiles.Count} shapes");
        }

        // Extrude from a part's face: it's picked, and more shapes and faces can be.
        void StartFaceExtrude(CadPart part, PartFace face)
        {
            BeginStage(false, SketchMath.Profiles(m_Document.Sketch));
            m_DepthFaces.Add((part, face));
            AfterPickChange();
            Debug.Log($"[Workshop] Extrude: from the {FaceMath.Name(face)} of {part.name}");
        }

        void BeginStage(bool cut, List<SketchProfile> profiles)
        {
            FinishPinch();
            CancelEntity();
            EndDialChange();
            m_PickingPlane = false;
            SetFaceTool(FaceTool.None);
            m_StageProfiles = profiles;
            m_DepthProfiles.Clear();
            m_DepthFaces.Clear();
            m_HoverProfile = -1;
            m_HoverStageFace = false;
            m_DepthStage = true;
            m_Picking = true;
            m_DepthCut = cut;
            m_ThroughAll = cut;
            m_DepthMm = cut ? m_LastCutMm : m_LastExtrudeMm;
            m_Ring.Show(k_PickBar);
            m_Dirty = true;
        }

        void NextStage()
        {
            if (!m_DepthStage || !m_Picking)
                return;
            if (PickCount == 0)
            {
                Show($"Pick at least one {(m_DepthCut ? "area" : "area or face")} first: point at it and {m_Input.SelectVerb}.", 3f);
                return;
            }
            m_Picking = false;
            m_HoverProfile = -1;
            m_HoverStageFace = false;
            m_Ring.Show(k_DepthBar);
            UpdateDepthPreview();
            m_Dirty = true;
        }

        void BackToPicks()
        {
            if (!m_DepthStage || m_Picking)
                return;
            m_Picking = true;
            m_DepthDragging = false;
            m_Ring.Show(k_PickBar);
            UpdateDepthPreview();
            m_Dirty = true;
        }

        // After picking or dropping: where the depth is dragged from (the picks' middle), which way
        // (the sketch's normal, or the face's when only faces are picked), and the preview.
        void AfterPickChange()
        {
            var sum = Vector3.zero;
            var count = 0;
            foreach (var data in m_Document.PlanExtrude(0f, m_DepthProfiles.Count > 0 || m_DepthFaces.Count > 0 ? m_DepthProfiles : null))
            {
                sum += data.positionMm;
                count++;
            }
            foreach (var (part, face) in m_DepthFaces)
            {
                if (part == null)
                    continue;
                sum += FaceMath.Center(part.Data, face);
                count++;
            }
            if (count > 0)
                m_DepthAnchorMm = sum / count;
            m_DepthNormal = m_DepthProfiles.Count == 0 && m_DepthFaces.Count > 0 && m_DepthFaces[0].part != null
                ? FaceMath.Normal(m_DepthFaces[0].part.Data, m_DepthFaces[0].face)
                : m_Document.SketchPlane.Normal;
            UpdateDepthPreview();
            m_Dirty = true;
        }

        // Whether what the select began on is picked already.
        bool PressIsPicked() =>
            m_PressProfile >= 0 ? m_DepthProfiles.Contains(m_PressProfile)
            : m_PressHasFace && m_DepthFaces.FindIndex(f => f.part == m_PressPart && f.face == m_PressFace) >= 0;

        // Picks what the select began on; false if there's nothing there to pick.
        bool PickPress()
        {
            if (m_PressProfile >= 0)
            {
                m_DepthProfiles.Add(m_PressProfile);
            }
            else if (m_PressHasFace && m_PressPart != null)
            {
                if (!FaceMath.CanExtrude(m_PressPart.Data, m_PressFace))
                {
                    Show("Extrude works on the flat faces of boxes and the ends of cylinders and extruded shapes.", 3f);
                    return false;
                }
                m_DepthFaces.Add((m_PressPart, m_PressFace));
            }
            else
            {
                return false;
            }
            m_Input.Haptic(m_Hand, 0.4f, 0.03f);
            AfterPickChange();
            return true;
        }

        void DropPress()
        {
            if (m_PressProfile >= 0)
                m_DepthProfiles.Remove(m_PressProfile);
            else if (m_PressHasFace)
                m_DepthFaces.RemoveAll(f => f.part == m_PressPart && f.face == m_PressFace);
            else
                return;
            m_Input.Haptic(m_Hand, 0.25f, 0.02f);
            AfterPickChange();
        }

        // What the pointer is on that can be picked: a shape of the sketch, or (for Extrude) a face
        // of a part, whichever is nearer along the ray.
        void UpdateStageHover()
        {
            var wasProfile = m_HoverProfile;
            var wasFace = m_HoverStageFace ? (m_HoverStagePart, m_HoverStageFaceKind) : default;
            m_HoverProfile = -1;
            m_HoverStageFace = false;
            var ray = PointerRay();
            var best = float.MaxValue;
            if (RayToSketch(ray, out var sketchMm, out var distance))
            {
                var index = SketchMath.ProfileAt(m_StageProfiles, sketchMm);
                if (index >= 0)
                {
                    m_HoverProfile = index;
                    best = distance * CadUnits.MmPerMetre;
                }
            }
            // A sketch on a part's face lies right on it: the shape wins unless the face is clearly nearer.
            if (!m_DepthCut && FaceUnderPointer(null, out var part, out var face, out var hit, out _) &&
                Vector3.Distance(hit, ToBenchMm(ray.origin)) < best - 2f)
            {
                m_HoverProfile = -1;
                m_HoverStageFace = true;
                m_HoverStagePart = part;
                m_HoverStageFaceKind = face;
            }
            var changed = m_HoverProfile != wasProfile ||
                          (m_HoverStageFace ? (m_HoverStagePart, m_HoverStageFaceKind) : default) != wasFace;
            if (changed && (m_HoverProfile >= 0 || m_HoverStageFace))
                m_Input.Haptic(m_Hand, 0.15f, 0.015f);
        }

        // Outlines the picked shapes and faces (green) and the one under the pointer.
        void DrawStagePicks()
        {
            var picked = new Color(0.3f, 1f, 0.5f);
            var hover = new Color(0.3f, 0.85f, 1f);
            var plane = m_Document.SketchPlane;
            void Area(int index, Color line, Color fill, float width)
            {
                var profile = m_StageProfiles[index];
                foreach (var outline in SketchMath.ProfileLoops(profile))
                {
                    var loop = new List<Vector3>();
                    foreach (var p in outline)
                        loop.Add(plane.ToBench(p, 0.6f));
                    m_Faces.AddLoop(loop, line, width);
                }
                var fillOutline = profile.Holes.Count == 0 ? SketchMath.ProfileOutline(profile) : SketchMath.Bridge(profile);
                m_Faces.AddFill(fillOutline, p => plane.ToBench(p, 0.4f), fill);
            }
            var pickedFill = new Color(0.06f, 0.22f, 0.1f);
            var hoverFill = new Color(0.08f, 0.24f, 0.3f);
            foreach (var index in m_DepthProfiles)
            {
                if (index < m_StageProfiles.Count)
                    Area(index, picked, pickedFill, 2.5f);
            }
            foreach (var (part, face) in m_DepthFaces)
            {
                if (part == null)
                    continue;
                m_Faces.Add(part.Data, face, picked, 2.5f);
                m_Faces.AddFillLoop(FaceMath.Outline(part.Data, face), pickedFill);
            }
            DrawDepthArrow();
            if (!m_Picking)
                return;
            if (m_HoverProfile >= 0 && m_HoverProfile < m_StageProfiles.Count)
            {
                Area(m_HoverProfile, hover, hoverFill, 1.5f);
            }
            else if (m_HoverStageFace)
            {
                var ok = FaceMath.CanExtrude(m_HoverStagePart.Data, m_HoverStageFaceKind);
                m_Faces.Add(m_HoverStagePart.Data, m_HoverStageFaceKind, ok ? hover : new Color(1f, 0.35f, 0.3f));
                if (ok)
                    m_Faces.AddFillLoop(FaceMath.Outline(m_HoverStagePart.Data, m_HoverStageFaceKind), hoverFill);
            }
        }

        // An arrow from the picks' middle as far as they go (into the face for a cut), with the depth
        // on it, facing the user.
        void DrawDepthArrow()
        {
            var show = PickCount > 0 && !m_Picking;
            if (m_DepthText.gameObject.activeSelf != show)
                m_DepthText.gameObject.SetActive(show);
            if (!show)
                return;
            var normal = m_DepthNormal.normalized;
            var into = m_DepthCut && !m_Document.SketchPlane.IsBench;
            var length = m_DepthCut && m_ThroughAll ? ThroughDepthMm() : m_DepthMm;
            var tip = m_DepthAnchorMm + normal * (into ? -length : length);
            var head = (tip - m_DepthAnchorMm).normalized;
            var side = Vector3.Cross(head, Mathf.Abs(Vector3.Dot(head, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up).normalized;
            var barb = Mathf.Clamp(length * 0.15f, 2f, 8f);
            m_Faces.AddLoop(new List<Vector3> { m_DepthAnchorMm, tip }, Color.white, 1.2f);
            m_Faces.AddLoop(new List<Vector3> { tip - head * barb + side * barb * 0.6f, tip, tip - head * barb - side * barb * 0.6f },
                Color.white, 1.2f);

            m_DepthText.text = m_DepthCut && m_ThroughAll ? "through all" : $"{CadUnits.Mm(m_DepthMm)} mm";
            var world = m_PartsRoot.TransformPoint(tip * CadUnits.MetresPerMm);
            var eye = m_Input.Head.position;
            var distance = Vector3.Distance(eye, world);
            var position = world + Vector3.up * Mathf.Max(0.01f, distance * 0.03f);
            m_DepthText.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - eye, Vector3.up));
            m_DepthText.transform.localScale = Vector3.one * distance * 0.03f;
        }

        void CommitDepth()
        {
            if (!m_DepthStage)
                return;
            if (m_Picking)
            {
                NextStage();
                return;
            }
            if (PickCount == 0)
            {
                Show($"Pick at least one {(m_DepthCut ? "shape" : "shape or face")} first: point at it and {m_Input.SelectVerb}.", 3f);
                return;
            }
            var cut = m_DepthCut;
            var depth = m_DepthMm;
            var throughAll = m_ThroughAll;
            var profiles = new List<int>(m_DepthProfiles);
            var faces = new List<(CadPart part, PartFace face)>(m_DepthFaces);
            EndDepth();
            var left = "";
            if (cut)
            {
                var started = Time.realtimeSinceStartup;
                var count = m_Document.Cut(throughAll ? null : depth, profiles);
                if (count == 0)
                {
                    Show("Nothing to cut: the shapes picked aren't over a part.");
                    return;
                }
                if (!throughAll)
                    m_LastCutMm = depth;
                var how = throughAll
                    ? m_Document.SketchPlane.IsBench ? "up through everything" : "into the face, all the way through"
                    : $"{CadUnits.Mm(depth)} mm deep";
                Debug.Log($"[Workshop] Cut {count} parts with {profiles.Count} shapes {how} in {(Time.realtimeSinceStartup - started) * 1000f:F0} ms");
                left = LeaveSketchIfDone();
                Show($"Cut {(count == 1 ? "1 part" : $"{count} parts")} {how}.{left} Undo to put it back.", 5f);
                return;
            }

            m_Document.BeginChange();
            var made = profiles.Count > 0 ? m_Document.Extrude(depth, profiles) : new List<CadPart>();
            foreach (var (part, face) in faces)
            {
                if (part != null)
                    made.Add(m_Document.AddPart(FaceMath.ExtrudeFace(part.Data, face, depth), keepColor: true));
            }
            m_Document.EndChange();
            m_LastExtrudeMm = depth;
            Debug.Log($"[Workshop] Extruded {profiles.Count} shapes and {faces.Count} faces {CadUnits.Mm(depth)} mm; {m_Document.Parts.Count} parts");
            left = LeaveSketchIfDone();
            Show($"Extruded {made.Count} {(made.Count == 1 ? "shape" : "shapes")} {CadUnits.Mm(depth)} mm.{left}", 4f);
        }

        // Back to the part studio once the sketch has nothing closed left to use; otherwise stays, and
        // says so.
        string LeaveSketchIfDone()
        {
            if (SketchMath.Profiles(m_Document.Sketch).Count > 0)
                return " The shapes you didn't pick are still in the sketch.";
            ExitSketch();
            return "";
        }

        void CancelDepth()
        {
            if (!m_DepthStage)
                return;
            EndDepth();
            Show("Cancelled: the sketch is as it was.", 2f);
        }

        // Out of the depth stage, with the previews gone and the parts as they were.
        void EndDepth()
        {
            m_DepthStage = false;
            m_Picking = false;
            m_DepthDragging = false;
            m_DepthText.gameObject.SetActive(false);
            m_HoverProfile = -1;
            m_HoverStageFace = false;
            RestoreCutPreview();
            foreach (var preview in m_Previews)
            {
                if (preview != null)
                    Destroy(preview.gameObject);
            }
            m_Previews.Clear();
            m_Ring.Show(m_Mode == Mode.Sketch ? k_SketchBar : k_PartBar);
            m_Dirty = true;
        }

        void UpdateDepthPreview()
        {
            RestoreCutPreview();
            if (!m_DepthCut)
            {
                var plan = new List<PartData>();
                foreach (var data in m_Picking ? new List<PartData>() : m_Document.PlanExtrude(m_DepthMm, m_DepthProfiles))
                {
                    var preview = data;
                    preview.colorIndex = 1;
                    plan.Add(preview);
                }
                foreach (var (part, face) in m_DepthFaces)
                {
                    if (part != null && !m_Picking)
                        plan.Add(FaceMath.ExtrudeFace(part.Data, face, m_DepthMm));
                }
                for (var i = 0; i < plan.Count; i++)
                {
                    if (i < m_Previews.Count)
                    {
                        m_Previews[i].SetData(plan[i]);
                        continue;
                    }
                    var preview = CadPart.Create(m_PartsRoot, m_PartMaterial, plan[i]);
                    preview.name = "Extrude Preview";
                    m_Previews.Add(preview);
                }
                for (var i = m_Previews.Count - 1; i >= plan.Count; i--)
                {
                    if (m_Previews[i] != null)
                        Destroy(m_Previews[i].gameObject);
                    m_Previews.RemoveAt(i);
                }
                return;
            }
            if (m_DepthProfiles.Count == 0 || m_Picking)
                return;
            foreach (var pair in m_Document.PlanCut(m_ThroughAll ? null : m_DepthMm, out _, m_DepthProfiles))
            {
                m_CutOriginals[pair.Key] = pair.Key.Data;
                pair.Key.SetData(pair.Value);
            }
        }

        void RestoreCutPreview()
        {
            foreach (var pair in m_CutOriginals)
            {
                if (pair.Key != null)
                    pair.Key.SetData(pair.Value);
            }
            m_CutOriginals.Clear();
        }

        // How deep "through all" goes now, to carry on from when it's dragged or dialled.
        float ThroughDepthMm()
        {
            var (bottom, top) = CutMath.Depth(m_Document.SketchPlane, m_Document.Parts);
            return m_Document.SketchPlane.IsBench ? top : -bottom;
        }

        void SetDepth(float mm)
        {
            mm = Mathf.Min(CadSnap.Size(mm), k_MaxDepthMm);
            if (!m_ThroughAll && Mathf.Approximately(mm, m_DepthMm))
                return;
            m_ThroughAll = false;
            m_DepthMm = mm;
            UpdateDepthPreview();
            m_Input.Haptic(m_Hand, 0.3f, 0.025f);
            m_Dirty = true;
        }

        void StepDepth(int direction) =>
            SetDepth((m_DepthCut && m_ThroughAll ? ThroughDepthMm() : m_DepthMm) + direction * CadSnap.GridMm);

        void ThroughAll()
        {
            if (!m_DepthStage || !m_DepthCut || m_ThroughAll)
                return;
            m_ThroughAll = true;
            UpdateDepthPreview();
            m_Dirty = true;
        }

        // A select in the depth stage: picks the shape or face it's on, if it isn't yet, and drags the
        // depth; let go without dragging on one picked before, it drops it.
        bool BeginDepthDrag()
        {
            if (m_Picking)
            {
                m_PressProfile = m_HoverProfile;
                m_PressHasFace = m_HoverStageFace;
                m_PressPart = m_HoverStagePart;
                m_PressFace = m_HoverStageFaceKind;
                if (PressIsPicked())
                    DropPress();
                else
                    PickPress();
                return true;
            }
            // After Next a press anywhere drags the depth.
            m_PressPicked = true;
            m_DepthDragging = true;
            m_DepthMoved = false;
            m_DepthHasGrab = DepthAlong(out m_DepthGrabAlong);
            m_DepthGrabMm = m_DepthCut && m_ThroughAll ? ThroughDepthMm() : m_DepthMm;
            m_Input.SetPressed(m_Hand, true);
            return true;
        }

        // How far along the sketch's normal (through the profiles' middle) the pointer is, in mm.
        // The pointer is followed on a plane through that line, turned to face the user, so the depth
        // follows the pointer up and down even looking straight down the line (at a sketch on the
        // bench, say).
        bool DepthAlong(out float along)
        {
            along = 0f;
            var ray = PointerRay();
            var origin = ToBenchMm(ray.origin);
            var direction = m_PartsRoot.InverseTransformDirection(ray.direction);
            var normal = m_DepthNormal.normalized;
            if (WorkshopMath.RayToLinePlane(m_DepthAnchorMm, normal, ToBenchMm(m_Input.Head.position), origin, direction, out var onPlane))
            {
                along = Vector3.Dot(onPlane - m_DepthAnchorMm, normal);
                return true;
            }
            if (!HandleMath.ClosestOnLine(m_DepthAnchorMm, normal, origin, direction, out var point))
                return false;
            along = Vector3.Dot(point - m_DepthAnchorMm, normal);
            return true;
        }

        void UpdateDepthDrag()
        {
            if (!m_DepthDragging || !m_DepthHasGrab || !DepthAlong(out var along))
                return;
            var moved = along - m_DepthGrabAlong;
            if (Mathf.Abs(moved) > 2f)
                m_DepthMoved = true;
            if (!m_DepthMoved)
                return;
            // Extruding grows out of the face; cutting goes into it, except up from the bench.
            var into = m_DepthCut && !m_Document.SketchPlane.IsBench;
            SetDepth(m_DepthGrabMm + (into ? -moved : moved));
        }

        string DepthLabel() => !m_DepthCut ? $"Extrude {CadUnits.Mm(m_DepthMm)} mm"
            : m_ThroughAll ? "Cut through all" : $"Cut {CadUnits.Mm(m_DepthMm)} mm deep";

        // ---------- part features ----------

        // The selected part's shape taken out of every part it overlaps; then it's gone.
        void SubtractSelected()
        {
            var tool = m_Document.Selected;
            if (tool == null)
                return;
            var name = tool.name;
            var count = m_Document.Subtract(tool);
            if (count == 0)
            {
                Show("Move this part into another first: Subtract takes its shape out of the parts it overlaps.");
                return;
            }
            Debug.Log($"[Workshop] Subtracted {name} from {count} parts");
            Show($"Took {name} out of {(count == 1 ? "1 part" : $"{count} parts")}. Undo to put it back.", 5f);
        }

        // ---------- merge ----------

        void StartMerge()
        {
            var target = m_Document.Selected;
            if (target == null)
            {
                Show("Select a part first, then Merge to join others to it.");
                return;
            }
            if (m_Document.Parts.Count < 2)
            {
                Show("Merge needs another part to join.");
                return;
            }
            FinishPinch();
            EndDialChange();
            SetFaceTool(FaceTool.None);
            m_MergeStage = true;
            m_MergeTarget = target;
            m_MergePicks.Clear();
            m_Ring.Show(k_MergeBar);
            m_Dirty = true;
        }

        bool MergeClick(GameObject gazeTarget)
        {
            var part = gazeTarget != null ? gazeTarget.GetComponentInParent<CadPart>() : null;
            if (part == null || part == m_MergeTarget)
                return true;
            var picked = !m_MergePicks.Remove(part);
            if (picked)
                m_MergePicks.Add(part);
            part.SetSelected(picked);
            m_Input.Haptic(m_Hand, picked ? 0.4f : 0.25f, 0.03f);
            m_Dirty = true;
            return true;
        }

        void CommitMerge()
        {
            if (!m_MergeStage)
                return;
            if (m_MergePicks.Count == 0)
            {
                Show($"Pick a part to join first: point at it and {m_Input.SelectVerb}.", 3f);
                return;
            }
            if (!WorkshopMath.AllTouch(m_MergeTarget.Data, m_MergePicks.ConvertAll(p => p.Data)))
            {
                Show("Every part must touch or overlap the others to merge.", 4f);
                return;
            }
            var target = m_MergeTarget;
            var picks = new List<CadPart>(m_MergePicks);
            EndMerge();
            var started = Time.realtimeSinceStartup;
            var made = m_Document.Merge(target, picks);
            if (made == null)
                return;
            Debug.Log($"[Workshop] Merged {picks.Count + 1} parts in {(Time.realtimeSinceStartup - started) * 1000f:F0} ms");
            Show($"Merged {picks.Count + 1} parts into one. Undo to split them again.", 5f);
        }

        void EndMerge()
        {
            foreach (var part in m_MergePicks)
            {
                if (part != null && part != m_Document.Selected)
                    part.SetSelected(false);
            }
            m_MergePicks.Clear();
            m_MergeStage = false;
            m_MergeTarget = null;
            m_Ring.Show(m_Mode == Mode.Sketch ? k_SketchBar : k_PartBar);
            m_Dirty = true;
        }

        // ---------- shell: wall and open faces ----------

        // Shell asks first: the part shows hollowed as it would be, open at the top to begin with. The
        // dial (or Thinner/Thicker) sets the wall in half millimetres; selecting a face of the part
        // opens or closes it (any face of a box, the ends of a cylinder or extruded shape). Done,
        // Confirm or Shell again makes it, as one undo step; Cancel leaves the part as it was.
        void StartShell()
        {
            if (m_ShellStage)
            {
                CommitShell();
                return;
            }
            var part = m_Document.Selected;
            if (part == null)
                return;
            if (part.Data.shape is PartShape.Sphere or PartShape.Wedge)
            {
                Show("Shell works on boxes, cylinders and extruded shapes.");
                return;
            }
            FinishPinch();
            EndDialChange();
            SetFaceTool(FaceTool.None);
            m_ShellStage = true;
            m_ShellPart = part;
            m_ShellOriginal = part.Data;
            m_ShellOpen = FaceMath.Bit(PartFace.Top);
            // A wall the part can take: the last one used, thinner if need be.
            while (m_ShellWallMm > k_MinWallMm && !FaceMath.TryShell(m_ShellOriginal, m_ShellWallMm, m_ShellOpen, out _))
                m_ShellWallMm = Mathf.Max(k_MinWallMm, m_ShellWallMm - k_WallStepMm);
            m_Ring.Show(k_ShellBar);
            UpdateShellPreview();
            Debug.Log($"[Workshop] Shell {part.name}: choosing the wall and open faces");
        }

        void UpdateShellPreview()
        {
            if (m_ShellPart == null)
                return;
            m_ShellValid = FaceMath.TryShell(m_ShellOriginal, m_ShellWallMm, m_ShellOpen, out var shelled);
            m_ShellPart.SetData(m_ShellValid ? shelled : m_ShellOriginal);
            m_Dirty = true;
        }

        void StepWall(int direction)
        {
            var wall = Mathf.Clamp(m_ShellWallMm + direction * k_WallStepMm, k_MinWallMm, k_MaxWallMm);
            if (Mathf.Approximately(wall, m_ShellWallMm))
                return;
            if (!FaceMath.TryShell(m_ShellOriginal, wall, m_ShellOpen, out _))
            {
                Show($"A {CadUnits.Mm(wall)} mm wall would fill the part.", 2f);
                return;
            }
            m_ShellWallMm = wall;
            UpdateShellPreview();
            m_Input.Haptic(m_Hand, 0.3f, 0.025f);
        }

        // A select in the shell stage: on one of the part's faces, opens or closes it.
        bool ShellClick()
        {
            if (!m_HasHoverFace || m_HoverPart != m_ShellPart)
            {
                Show("Point at a face of the part to open or close it.", 2f);
                return true;
            }
            if (!FaceMath.CanOpen(m_ShellOriginal, m_HoverFace))
            {
                Show("Only the top and bottom of a round or sketched part can be open.", 3f);
                return true;
            }
            m_ShellOpen ^= FaceMath.Bit(m_HoverFace);
            UpdateShellPreview();
            m_Input.Haptic(m_Hand, 0.4f, 0.03f);
            return true;
        }

        void CommitShell()
        {
            if (!m_ShellStage)
                return;
            var part = m_ShellPart;
            var valid = FaceMath.TryShell(m_ShellOriginal, m_ShellWallMm, m_ShellOpen, out var shelled) && m_ShellValid;
            EndShell();
            if (part == null || !valid)
                return;
            m_Document.Modify(part, _ => shelled);
            var open = m_ShellOpen == 0 ? "closed all round (hollow inside)" : $"open at the {FaceMath.Names(m_ShellOpen)}";
            Debug.Log($"[Workshop] Shelled {part.name}: {CadUnits.Mm(m_ShellWallMm)} mm walls, {open}");
            Show($"Hollowed with {CadUnits.Mm(m_ShellWallMm)} mm walls, {open}.", 4f);
        }

        void CancelShell()
        {
            if (m_ShellStage)
                EndShell();
        }

        // Out of the shell stage, with the part as it was (CommitShell then makes it, with undo).
        void EndShell()
        {
            m_ShellStage = false;
            if (m_ShellPart != null)
                m_ShellPart.SetData(m_ShellOriginal);
            m_ShellPart = null;
            m_Ring.Show(m_Mode == Mode.Sketch ? k_SketchBar : k_PartBar);
            m_Dirty = true;
        }

        string ShellLabel() =>
            $"Shell {CadUnits.Mm(m_ShellWallMm)} mm, {(m_ShellOpen == 0 ? "closed" : $"open: {FaceMath.Names(m_ShellOpen)}")}";

        // ---------- push/pull: one face at a time ----------

        // Turns a face tool on (or off, if it's on already).
        void SetFaceTool(FaceTool tool)
        {
            if (tool != FaceTool.None && tool == m_FaceTool)
                tool = FaceTool.None;
            if (tool == FaceTool.Place && m_Document.Selected == null)
            {
                Show("Select the part to place first.");
                return;
            }
            var wasHole = m_FaceTool == FaceTool.Hole;
            m_FaceTool = tool;
            if (tool == FaceTool.Hole)
                m_Ring.Show(k_HoleBar);
            else if (wasHole)
                m_Ring.Show(m_Mode == Mode.Sketch ? k_SketchBar : k_PartBar);
            var verb = m_Input.SelectVerb;
            switch (tool)
            {
                case FaceTool.PushPull:
                    Show($"Push/pull: point at a face of any part, {verb} and drag it out or in.", 3f);
                    break;
                case FaceTool.ExtrudeFace:
                    Show($"Extrude: point at a face of a part and {verb} to grow a new part out of it.", 3f);
                    break;
                case FaceTool.Place:
                    Show($"Place: point at a face of another part, or the bench, and {verb} to stand {m_Document.Selected.name} on it.", 3f);
                    break;
                case FaceTool.Hole:
                    Show($"Hole: point at a part and {verb} to drill a Ø{CadUnits.Mm(m_HoleMm)} mm hole straight through it.", 3f);
                    break;
            }
            m_Dirty = true;
        }

        // A select with a face tool on: true if it did something with it.
        bool FaceToolClick()
        {
            switch (m_FaceTool)
            {
                case FaceTool.PushPull:
                    return BeginFaceDrag();
                case FaceTool.ExtrudeFace:
                    if (!m_HasHoverFace)
                        return false;
                    if (!FaceMath.CanExtrude(m_HoverPart.Data, m_HoverFace))
                    {
                        Show("Extrude works on the flat faces of boxes and the ends of cylinders and extruded shapes.", 3f);
                        return true;
                    }
                    StartFaceExtrude(m_HoverPart, m_HoverFace);
                    return true;
                case FaceTool.Place:
                {
                    var part = m_Document.Selected;
                    if (!m_HasSurface || part == null)
                        return false;
                    var placed = FaceMath.PlaceOn(part.Data, m_SurfaceMm, m_SurfaceNormal);
                    m_Document.Modify(part, _ => placed);
                    var on = m_SurfacePart != null ? m_SurfacePart.name : "the bench";
                    Debug.Log($"[Workshop] Placed {part.name} on {on}");
                    Show($"Placed {part.name} on {on}.", 3f);
                    m_Input.Haptic(m_Hand, 0.5f, 0.04f);
                    SetFaceTool(FaceTool.None);
                    return true;
                }
                case FaceTool.Hole:
                {
                    var part = m_SurfacePart;
                    if (!m_HasSurface || part == null)
                        return false;
                    var tool = HoleTool(part);
                    m_Document.Modify(part, d => CutMath.WithCut(d, tool));
                    Debug.Log($"[Workshop] Drilled a Ø{CadUnits.Mm(m_HoleMm)} mm hole in {part.name}");
                    m_Input.Haptic(m_Hand, 0.5f, 0.04f);
                    return true;
                }
            }
            return false;
        }

        // The hole the Hole tool would drill at the surface point: through the whole part.
        PartData HoleTool(CadPart part) =>
            FaceMath.HoleTool(m_SurfaceMm, m_SurfaceNormal, m_HoleMm, CutMath.BoundsMm(part.Data).size.magnitude + 2f);

        void StepHole(int direction)
        {
            var size = Mathf.Clamp(m_HoleMm + direction * k_HoleStepMm, 1f, 100f);
            if (Mathf.Approximately(size, m_HoleMm))
                return;
            m_HoleMm = size;
            m_Input.Haptic(m_Hand, 0.3f, 0.025f);
            m_Dirty = true;
        }

        // The surface the pointer's ray meets first (a part's, not exclude's, or the bench's when
        // allowed), with the point snapped to the grid from the face's middle (to the grid on the
        // bench), as the sketch's origin is.
        bool SurfaceUnderPointer(CadPart exclude, bool allowBench, out CadPart part, out Vector3 pointMm, out Vector3 normal)
        {
            part = null;
            pointMm = default;
            normal = Vector3.up;
            var ray = PointerRay();
            var best = k_MaxPointerMetres;
            var found = false;
            foreach (var candidate in m_Document.Parts)
            {
                if (candidate == exclude)
                    continue;
                var collider = candidate.GetComponent<Collider>();
                if (collider == null || !collider.Raycast(ray, out var hit, best))
                    continue;
                best = hit.distance;
                part = candidate;
                found = true;
                var plane = WorkshopMath.FacePlane(candidate.Data, ToBenchMm(hit.point), m_PartsRoot.InverseTransformDirection(hit.normal));
                pointMm = plane.originMm;
                normal = plane.Normal;
            }
            if (allowBench && RayToBenchMm(ray, 0f, out var benchMm, out var benchDistance) && benchDistance < best &&
                Mathf.Abs(benchMm.x) <= WorkshopBench.PlateSizeMm * 0.5f && Mathf.Abs(benchMm.z) <= WorkshopBench.PlateSizeMm * 0.5f)
            {
                part = null;
                found = true;
                pointMm = new Vector3(CadSnap.Length(benchMm.x), 0f, CadSnap.Length(benchMm.z));
                normal = Vector3.up;
            }
            return found;
        }

        // The face of a part the pointer's ray enters first (only), in bench mm.
        bool FaceUnderPointer(CadPart only, out CadPart part, out PartFace face, out Vector3 hitMm, out Vector3 normal)
        {
            part = null;
            face = default;
            hitMm = default;
            normal = default;
            var ray = PointerRay();
            var origin = ToBenchMm(ray.origin);
            var direction = m_PartsRoot.InverseTransformDirection(ray.direction);
            var best = k_MaxPointerMetres * CadUnits.MmPerMetre;
            foreach (var candidate in m_Document.Parts)
            {
                if (only != null && candidate != only)
                    continue;
                var data = candidate == m_ShellPart ? m_ShellOriginal : candidate.Data;
                if (!FaceMath.RayToFace(data, origin, direction, out var f, out var distance, out var n) || distance >= best)
                    continue;
                best = distance;
                part = candidate;
                face = f;
                normal = n;
                hitMm = origin + direction * distance;
            }
            return part != null;
        }

        bool BeginFaceDrag()
        {
            if (!FaceUnderPointer(null, out var part, out var face, out var hit, out var normal))
                return false;
            EndDialChange();
            m_Document.Select(part);
            m_Document.BeginChange();
            m_FaceDrag = true;
            m_FacePart = part;
            m_FaceStart = part.Data;
            m_Face = face;
            m_FaceAnchorMm = hit;
            m_FaceNormal = normal;
            m_FaceHasGrab = FaceAlong(out m_FaceGrabAlong);
            m_Input.SetPressed(m_Hand, true);
            m_Input.Haptic(m_Hand, 0.5f, 0.04f);
            Debug.Log($"[Workshop] Pushing the {FaceMath.Name(face)} of {part.name}");
            return true;
        }

        // How far out along the face's normal the pointer is, from where the face was grabbed, in mm.
        bool FaceAlong(out float along)
        {
            along = 0f;
            var ray = PointerRay();
            if (!HandleMath.ClosestOnLine(m_FaceAnchorMm, m_FaceNormal, ToBenchMm(ray.origin),
                    m_PartsRoot.InverseTransformDirection(ray.direction), out var point))
                return false;
            along = Vector3.Dot(point - m_FaceAnchorMm, m_FaceNormal);
            return true;
        }

        void UpdateFaceDrag()
        {
            if (!m_FaceDrag)
                return;
            if (m_FacePart == null)
            {
                EndFaceDrag();
                return;
            }
            if (!m_FaceHasGrab || !FaceAlong(out var along))
                return;
            var next = FaceMath.Push(m_FaceStart, m_Face, along - m_FaceGrabAlong);
            var current = m_FacePart.Data;
            if (next.sizeMm == current.sizeMm && next.positionMm == current.positionMm)
                return;
            m_Document.ModifyLive(m_FacePart, next);
            m_Input.Haptic(m_Hand, 0.25f, 0.02f);
        }

        void EndFaceDrag()
        {
            if (!m_FaceDrag)
                return;
            m_FaceDrag = false;
            m_Document.EndChange();
            if (m_FacePart != null)
            {
                var s = m_FacePart.Data.sizeMm;
                Debug.Log($"[Workshop] {m_FacePart.name} now {CadUnits.Mm(s.x)} × {CadUnits.Mm(s.z)} × {CadUnits.Mm(s.y)} mm");
            }
            m_FacePart = null;
        }

        // Outlines what the face tools would act on: the face under the pointer (shell, push/pull,
        // extrude), the face being dragged, the shell's open faces, where Place would stand the
        // selected part, and the hole Hole would drill.
        void UpdateFaces()
        {
            var wasFace = m_HasHoverFace ? (m_HoverPart, m_HoverFace) : default;
            m_HasHoverFace = false;
            m_HasSurface = false;
            var partTools = m_Bench != null && m_Mode == Mode.Part && !m_DepthStage;
            var boxFaces = m_Bench != null && (m_ShellStage ||
                                               (partTools && !m_FaceDrag && m_FaceTool is FaceTool.PushPull or FaceTool.ExtrudeFace));
            if (boxFaces && FaceUnderPointer(m_ShellStage ? m_ShellPart : null, out var part, out var face, out _, out _))
            {
                m_HasHoverFace = true;
                m_HoverPart = part;
                m_HoverFace = face;
                if (wasFace != (part, face))
                    m_Input.Haptic(m_Hand, 0.15f, 0.015f);
            }
            if (partTools && m_FaceTool is FaceTool.Place or FaceTool.Hole)
            {
                var place = m_FaceTool == FaceTool.Place;
                m_HasSurface = SurfaceUnderPointer(place ? m_Document.Selected : null, place,
                    out m_SurfacePart, out m_SurfaceMm, out m_SurfaceNormal);
            }

            if (m_DepthStage && m_Picking && !m_DepthDragging)
                UpdateStageHover();

            m_Faces.Begin();
            if (m_DepthStage)
                DrawStagePicks();
            else if (m_DepthText.gameObject.activeSelf)
                m_DepthText.gameObject.SetActive(false);
            var good = new Color(0.3f, 1f, 0.5f);
            if (m_ShellStage && m_ShellPart != null)
            {
                for (var f = PartFace.Top; f <= PartFace.Side; f++)
                {
                    if (FaceMath.Has(m_ShellOpen, f) && FaceMath.CanOpen(m_ShellOriginal, f))
                        m_Faces.Add(m_ShellOriginal, f, new Color(1f, 0.6f, 0.2f), 2f);
                }
            }
            if (m_FaceDrag && m_FacePart != null)
            {
                m_Faces.Add(m_FacePart.Data, m_Face, good, 2f);
            }
            else if (m_HasHoverFace)
            {
                var data = m_HoverPart == m_ShellPart ? m_ShellOriginal : m_HoverPart.Data;
                var usable = m_FaceTool != FaceTool.ExtrudeFace || FaceMath.CanExtrude(data, m_HoverFace);
                m_Faces.Add(data, m_HoverFace, usable ? new Color(0.3f, 0.85f, 1f) : new Color(1f, 0.35f, 0.3f));
            }
            if (m_HasSurface && m_FaceTool == FaceTool.Place && m_Document.Selected != null)
            {
                // The part's footprint and top where it would stand.
                var placed = FaceMath.PlaceOn(m_Document.Selected.Data, m_SurfaceMm, m_SurfaceNormal);
                m_Faces.Add(placed, PartFace.Bottom, good, 2f);
                m_Faces.Add(placed, PartFace.Top, good);
            }
            if (m_HasSurface && m_FaceTool == FaceTool.Hole && m_SurfacePart != null)
                m_Faces.Add(HoleTool(m_SurfacePart), PartFace.Bottom, new Color(1f, 0.6f, 0.2f), 2f);
            m_Faces.End();
        }

        // Sets the selected part down on whatever is under it, or the bench.
        void DropSelected()
        {
            var part = m_Document.Selected;
            if (part == null)
                return;
            var others = new List<PartData>();
            foreach (var other in m_Document.Parts)
            {
                if (other != part)
                    others.Add(other.Data);
            }
            var y = WorkshopMath.DropY(part.Data, others);
            if (Mathf.Abs(y - part.Data.positionMm.y) < 0.05f)
            {
                Show("It's already resting on something.", 2f);
                return;
            }
            m_Document.Modify(part, d =>
            {
                d.positionMm.y = y;
                return d;
            });
            Debug.Log($"[Workshop] Dropped {part.name} to {CadUnits.Mm(y)} mm");
        }

        // ---------- buttons and the dial ----------

        // Undo and redo anywhere; confirm finishes (or, with nothing being drawn, leaves) the sketch;
        // cancel drops what's being drawn, leaves the sketch, or clears the selection.
        void UpdateButtons()
        {
            if (m_DepthStage)
            {
                if (m_Input.WasPressed(WorkshopButton.Confirm))
                    CommitDepth();
                else if (m_Input.WasPressed(WorkshopButton.Cancel))
                    CancelDepth();
                else if (m_Input.WasPressed(WorkshopButton.Undo))
                {
                    if (m_Picking)
                        CancelDepth();
                    else
                        BackToPicks();
                }
                return;
            }
            if (m_MergeStage)
            {
                if (m_Input.WasPressed(WorkshopButton.Confirm))
                    CommitMerge();
                else if (m_Input.WasPressed(WorkshopButton.Cancel) || m_Input.WasPressed(WorkshopButton.Undo))
                    EndMerge();
                return;
            }
            if (m_ShellStage)
            {
                if (m_Input.WasPressed(WorkshopButton.Confirm))
                    CommitShell();
                else if (m_Input.WasPressed(WorkshopButton.Cancel) || m_Input.WasPressed(WorkshopButton.Undo))
                    CancelShell();
                return;
            }
            if (m_FaceTool != FaceTool.None && !m_FaceDrag && m_Input.WasPressed(WorkshopButton.Cancel))
            {
                SetFaceTool(FaceTool.None);
                return;
            }
            if (m_Input.WasPressed(WorkshopButton.Undo))
            {
                EndDialChange();
                m_Document.Undo();
            }
            if (m_Input.WasPressed(WorkshopButton.Redo))
            {
                EndDialChange();
                m_Document.Redo();
            }
            if (m_Input.WasPressed(WorkshopButton.Confirm) && m_Mode == Mode.Sketch && !m_PickingPlane)
            {
                if (!m_HasOrigin)
                    ExitSketch();
                else if (m_Tool == SketchTool.Line)
                    CancelEntity(); // ends the chain; what's drawn stays
                else if (m_HasCursor)
                    FinishEntity();
            }
            if (m_Input.WasPressed(WorkshopButton.Cancel))
            {
                if (m_Mode == Mode.Sketch && m_HasOrigin)
                    CancelEntity();
                else if (m_Mode == Mode.Sketch)
                    ExitSketch();
                else if (m_Dragged == null)
                    m_Document.Select(null);
            }
        }

        // The dial: up and down step the active field (the last one -/+ was used on; H to begin
        // with), left and right turn the part 15 degrees, each step a buzz. A turn of the dial is one
        // undo step, closed once it's let go for a moment.
        void UpdateDial()
        {
            var now = Time.unscaledTime;
            var dial = m_Input.Dial;
            var up = m_DialY.Update(dial.y, now) + m_Input.DialSteps;
            var across = m_DialX.Update(dial.x, now);
            if (m_DepthStage)
            {
                if (up != 0 && !m_Picking)
                    StepDepth(Math.Sign(up));
                return;
            }
            if (m_ShellStage)
            {
                if (up != 0)
                    StepWall(Math.Sign(up));
                return;
            }
            if (m_FaceTool == FaceTool.Hole)
            {
                if (up != 0)
                    StepHole(Math.Sign(up));
                return;
            }
            var part = m_Document.Selected;
            if (part == null || m_Mode != Mode.Part || m_Dragged != null || m_DialField == null)
            {
                EndDialChange();
                return;
            }
            if (up != 0)
                DialStep(part, m_DialField, Math.Sign(up), now);
            if (across != 0 && m_TurnField != null)
                DialStep(part, m_TurnField, across, now);
            if (m_DialOpen && !m_DialY.Held && !m_DialX.Held && now - m_DialLastStep > 0.6f)
                EndDialChange();
        }

        void DialStep(CadPart part, Field field, int direction, float now)
        {
            if (!m_DialOpen)
            {
                m_Document.BeginChange();
                m_DialOpen = true;
            }
            var data = part.Data;
            var next = field.Set(data, field.Snap(field.Get(data) + direction * field.Step()));
            m_DialLastStep = now;
            if (field.Get(next).Equals(field.Get(data)))
                return; // at a limit
            m_Document.ModifyLive(part, next);
            m_Input.Haptic(m_Hand, 0.3f, 0.025f);
        }

        void EndDialChange()
        {
            if (!m_DialOpen)
                return;
            m_DialOpen = false;
            m_Document.EndChange();
        }

        // Puts the bench where the input found a table (the Quest's scene, the editor's pretend
        // table), under an anchor of its own.
        bool PlaceOwnBench(Pose spot)
        {
            m_OwnAnchor = new GameObject("Bench Anchor");
            m_OwnAnchor.transform.SetParent(transform, false);
            m_OwnAnchor.transform.SetPositionAndRotation(spot.position, spot.rotation);
            OnPlaced(Instantiate(m_BenchPrefab, m_OwnAnchor.transform));
            return true;
        }

        // ---------- the selected part's handles ----------

        // A select on one of the selected part's handles, touched (the grip point near it) or pointed
        // at, starts dragging it, as one undo step.
        bool TryBeginHandleDrag(Hand hand, GameObject target)
        {
            var part = m_Document.Selected;
            if (part == null || m_Handles.Part != part)
                return false;
            var kind = default(HandleKind);
            var touch = m_Input.TryGetGrip(hand, out var grip) &&
                        m_Handles.TryNearest(ToBenchMm(grip), HandleMath.TouchReachMm, out kind);
            if (!touch && !m_Handles.TryGet(target, out kind))
                return false;

            EndDialChange();
            m_HandleKind = kind;
            m_HandlePart = part;
            m_HandleStart = part.Data;
            m_HandleByTouch = touch;
            if (touch)
            {
                m_Smoothing.Reset();
                m_HandleGrabMm = ToBenchMm(m_Smoothing.Filter(grip, Time.unscaledTimeAsDouble));
            }
            else if (!HandlePointMm(out m_HandleGrabMm))
            {
                m_HandleGrabMm = HandleMath.GrabPoint(m_HandleStart, kind);
            }
            m_Document.BeginChange();
            m_HandleDrag = true;
            m_Input.SetPressed(hand, true);
            m_Input.Haptic(hand, 0.5f, 0.04f);
            Debug.Log($"[Workshop] Dragging {part.name}'s {kind} handle by {(touch ? "touch" : "pointing")}");
            return true;
        }

        // Where the pointer is along the handle being dragged, in bench mm: on the arrow's (or the
        // corner's) line, nearest the ray; for the knob, where the ray meets the level of the ring.
        bool HandlePointMm(out Vector3 mm)
        {
            var ray = PointerRay();
            if (m_HandleKind == HandleKind.Turn)
                return RayToBenchMm(ray, m_HandleStart.positionMm.y, out mm, out _);
            var through = m_HandleKind == HandleKind.Scale ? HandleMath.Center(m_HandleStart) : HandleMath.GrabPoint(m_HandleStart, m_HandleKind);
            return HandleMath.ClosestOnLine(through, HandleMath.Axis(m_HandleStart, m_HandleKind),
                ToBenchMm(ray.origin), m_PartsRoot.InverseTransformDirection(ray.direction), out mm);
        }

        void UpdateHandleDrag()
        {
            if (!m_HandleDrag)
                return;
            if (m_HandlePart == null)
            {
                EndHandleDrag();
                return;
            }
            Vector3 now;
            if (m_HandleByTouch)
            {
                if (!m_Input.TryGetGrip(m_Hand, out var grip))
                    return;
                now = ToBenchMm(m_Smoothing.Filter(grip, Time.unscaledTimeAsDouble));
            }
            else if (!HandlePointMm(out now))
            {
                return;
            }
            var next = HandleMath.Drag(m_HandleKind, m_HandleStart, m_HandleGrabMm, now);
            var current = m_HandlePart.Data;
            if (next.sizeMm == current.sizeMm && next.rotationDeg == current.rotationDeg)
                return;
            m_Document.ModifyLive(m_HandlePart, next);
            // A tick for each step of the grid or the angle.
            m_Input.Haptic(m_Hand, 0.25f, 0.02f);
        }

        void EndHandleDrag()
        {
            if (!m_HandleDrag)
                return;
            m_HandleDrag = false;
            m_Document.EndChange();
            if (m_HandlePart != null)
                Debug.Log($"[Workshop] {m_HandlePart.name}: {HandleMath.Describe(m_HandleKind, m_HandlePart.Data)}");
            m_HandlePart = null;
        }

        // Shows the handles on the selected part in the part studio (not while it's being moved), and
        // lights the one the fingers or the pointer are on, with a tick as they reach it.
        void UpdateHandles()
        {
            m_Handles.Part = m_HandleDrag ? m_HandlePart
                : m_Bench != null && m_Mode == Mode.Part && m_Dragged == null && !m_DepthStage && !m_ShellStage && m_FaceTool == FaceTool.None
                    ? m_Document.Selected : null;
            HandleKind? hover = null;
            if (m_HandleDrag)
            {
                hover = m_HandleKind;
            }
            else if (m_Handles.Part != null)
            {
                if (m_Input.TryGetGrip(m_Hand, out var grip) && m_Handles.TryNearest(ToBenchMm(grip), HandleMath.TouchReachMm, out var touched))
                    hover = touched;
                else if (m_Handles.TryGet(m_Input.Target(m_Hand), out var pointed))
                    hover = pointed;
                if (hover.HasValue && hover != m_Handles.Hover)
                    m_Input.Haptic(m_Hand, 0.2f, 0.02f);
            }
            m_Handles.Hover = hover;
        }

        // Until the bench is down: the card saying to place it, and its outline where the pointer
        // would put it, if the device finds tables itself.
        void UpdateGuide()
        {
            if (m_Bench != null)
            {
                m_Guide.Hide();
                return;
            }
            var verb = m_Input.SelectVerb;
            Pose? spot = m_Input.TryFindBenchSpot(PointerRay(), out var pose) ? pose : null;
            var instructions = spot.HasValue
                ? $"Point your {m_Input.PointerName} at a table. The blue outline shows where the bench goes: {verb} to put it there."
                : $"Point your {m_Input.PointerName} (or look) at a table and {verb} to put the workbench there.";
            m_Guide.Show(instructions, spot, $"{Capital(verb)} to place");
        }

        // ---------- every frame ----------

        void Update()
        {
            if (m_Input == null)
                return;
            UpdateSessionText();
            UpdateKeyboard();
            if (m_Dragged == null && !m_SketchPinch && !m_InGrace && !m_HandleDrag && !m_DepthDragging && !m_FaceDrag)
                m_Hand = m_Input.PrimaryHand;
            var tracking = HandTracking();
            if (tracking && !m_WasTracking)
            {
                if (m_Dragged != null && !m_RayDrag)
                {
                    // The hand is back: carry on from where it is now, not from where it was lost.
                    m_Smoothing.Reset();
                    m_Input.TryGetGrip(m_Hand, out var grip);
                    var hand = m_Smoothing.Filter(grip, Time.unscaledTimeAsDouble);
                    m_LastHand = hand;
                    m_DragStartHandMm = ToBenchMm(hand);
                    m_DragStartPartMm = m_Dragged.Data.positionMm;
                }
            }
            if (tracking && !m_WasTracking)
                m_TrackedSince = Time.unscaledTime;
            m_WasTracking = tracking;
            if (m_InGrace)
            {
                var backOpen = tracking && Time.unscaledTime - m_TrackedSince > k_BackOpenSeconds &&
                               !m_Input.IsSelectHeld(m_Hand);
                if (backOpen || Time.unscaledTime > m_GraceUntil)
                {
                    Debug.Log(backOpen ? "[Workshop] Hand back open: letting go" : "[Workshop] Hand didn't come back: letting go");
                    FinishPinch();
                }
            }
            UpdateDrag(tracking);
            UpdateHandleDrag();
            UpdateDepthDrag();
            UpdateFaceDrag();
            UpdateSketch();
            UpdateButtons();
            UpdateDial();

            m_Selection.Part = m_Document.Selected;
            UpdateHandles();
            UpdateFaces();
            UpdateGuide();
            m_Ring.WorkPoint = m_Bench != null ? m_Bench.position : null;
            if (m_Dirty)
            {
                m_Dirty = false;
                Refresh();
            }
            m_Hint.text = Time.unscaledTime < m_MessageUntil ? m_Message : Hint();
        }

        string Hint()
        {
            var verb = m_Input.SelectVerb;
            if (m_Bench == null)
                return $"Point your {m_Input.PointerName} (or look) at a table and {verb} to put the workbench there.";
            if (m_HandleDrag && m_HandlePart != null)
                return $"{HandleMath.Describe(m_HandleKind, m_HandlePart.Data)}. Let go to finish.";
            if (m_ShellStage)
                return $"{ShellLabel()}. The stick (or Thinner/Thicker) sets the wall; point at a face and {verb} to open or close it. " +
                       "Done when it's right.";
            if (m_FaceDrag && m_FacePart != null)
            {
                var size = m_FacePart.Data.sizeMm;
                return $"Moving the {FaceMath.Name(m_Face)}: {CadUnits.Mm(size.x)} × {CadUnits.Mm(size.z)} × {CadUnits.Mm(size.y)} mm. Let go to finish.";
            }
            if (m_Mode == Mode.Part && m_FaceTool != FaceTool.None)
                return FaceToolHint(verb);
            if (m_MergeStage)
            {
                return m_MergePicks.Count == 0
                    ? $"Merge: point at each part to join to this one and {verb}. They must touch or overlap."
                    : $"{m_MergePicks.Count + 1} parts to merge. {Capital(verb)} more, or a picked one to drop it. Done to merge.";
            }
            if (m_DepthStage)
            {
                if (m_Picking)
                {
                    var what = m_DepthCut ? "area" : "area of the sketch (or a part's face)";
                    if (PickCount == 0)
                        return $"Point inside an {what} and {verb} to pick it.";
                    return $"{PickCount} picked. {Capital(verb)} more to add them, or a picked one to drop it. Next when ready.";
                }
                return $"{DepthLabel()}. Hold and drag, or use the stick, for the depth. Done to make it; Back to change the picks.";
            }
            if (m_Mode == Mode.Sketch)
            {
                if (m_PickingPlane)
                    return $"Point at the bench or a flat face of a part and {verb}: the sketch goes there, with its origin where you point.";
                if (m_HasOrigin)
                {
                    return m_Tool == SketchTool.Line
                        ? $"Point at the end and {verb}. Lines carry on from there; {verb} the same point again to stop."
                        : $"Point to size it and {verb} to finish. {Capital(verb)} the origin again to cancel.";
                }
                var draw = m_Tool switch
                {
                    SketchTool.Line => $"Point and {verb} to place the line's start.",
                    SketchTool.Rectangle => $"Point and {verb} to place the rectangle's first corner.",
                    SketchTool.CenterRectangle => $"Point and {verb} to place the rectangle's centre.",
                    SketchTool.Circle => $"Point and {verb} to place the circle's centre.",
                    SketchTool.Polygon => $"Point and {verb} to place the {SketchEntity.PolygonName(m_PolygonSides).ToLowerInvariant()}'s centre. " +
                                          "Tap Polygon again for more sides.",
                    _ => $"Point at a line or shape and {verb} to erase it.",
                };
                return m_ClosedProfiles > 0 ? $"{draw} Extrude turns the blue shapes into parts; Cut takes them out of parts." : draw;
            }
            if (m_Dragged != null)
                return "Move your hand to slide the part. Open your fingers to let go.";
            if (m_Handles.Hover.HasValue)
                return $"{Capital(verb)} and drag {HandleName(m_Handles.Hover.Value)}, or touch it and squeeze.";
            if (m_Document.Selected != null)
                return "Drag the arrows to resize it, the corner cube to scale it, the yellow knob to turn it. " +
                       $"{Capital(verb)} on the part and hold to slide it. The stick changes {m_DialField?.Label}.";
            return m_Document.Parts.Count == 0
                ? "Sketch a shape and extrude it, or add a part."
                : m_Input.HasGrabButton(m_Hand)
                    ? $"Point at a part and {verb} to select it; hold grip on it to move it. Its arrows resize it and its ring turns it."
                    : $"Point at a part and {verb} to select it, or touch it. Its arrows resize it and its ring turns it.";
        }

        string FaceToolHint(string verb)
        {
            switch (m_FaceTool)
            {
                case FaceTool.PushPull:
                    return m_HasHoverFace
                        ? $"{Capital(verb)} and drag the {FaceMath.Name(m_HoverFace)} of {m_HoverPart.name} out or in."
                        : "Push/pull: point at a face of a part to move just that face. Cancel (or Push/pull) to stop.";
                case FaceTool.ExtrudeFace:
                    if (!m_HasHoverFace)
                        return "Extrude: point at a face of a part to grow a new part out of it. Cancel to stop.";
                    return FaceMath.CanExtrude(m_HoverPart.Data, m_HoverFace)
                        ? $"{Capital(verb)} to extrude the {FaceMath.Name(m_HoverFace)} of {m_HoverPart.name}, then set how far."
                        : $"The {FaceMath.Name(m_HoverFace)} of a {m_HoverPart.Data.shape.ToString().ToLowerInvariant()} can't be extruded: try a flat face.";
                case FaceTool.Place:
                    if (m_Document.Selected == null)
                        return "Select a part to place.";
                    return m_HasSurface
                        ? $"{Capital(verb)} to stand {m_Document.Selected.name} on {(m_SurfacePart != null ? $"{m_SurfacePart.name}" : "the bench")} there."
                        : $"Point at a face of another part, or the bench, to stand {m_Document.Selected.name} on it.";
                case FaceTool.Hole:
                    return m_HasSurface && m_SurfacePart != null
                        ? $"{Capital(verb)} to drill a Ø{CadUnits.Mm(m_HoleMm)} mm hole through {m_SurfacePart.name}. The stick (or Smaller/Bigger) sizes it."
                        : $"Hole: point at a part. Ø{CadUnits.Mm(m_HoleMm)} mm; the stick (or Smaller/Bigger) sizes it. Done to stop.";
            }
            return "";
        }

        static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        static string HandleName(HandleKind kind) => kind switch
        {
            HandleKind.Width => "the red arrow to change the width",
            HandleKind.Depth => "the blue arrow to change the depth",
            HandleKind.Height => "the green arrow to change the height",
            HandleKind.Scale => "the corner cube to scale the whole part",
            _ => "the yellow knob round the ring to turn the part",
        };

        void Show(string message, float seconds = 4f)
        {
            m_Message = message;
            m_MessageUntil = Time.unscaledTime + seconds;
        }

        // ---------- plugins ----------

        void LoadPlugins()
        {
            m_PluginStore.Load();
            foreach (var info in m_PluginStore.Plugins)
            {
                if (info.enabled)
                    LoadPlugin(info);
            }
        }

        bool LoadPlugin(PluginInfo info)
        {
            var plugin = LuaPlugin.Load(info.id, m_PluginStore.ReadCode(info), m_Document, text => Show(text), out var error);
            if (plugin == null)
            {
                Debug.LogWarning($"[Workshop] Plugin failed to load: {error}");
                Show(error, 6f);
                return false;
            }
            m_LoadedPlugins[info.id] = plugin;
            return true;
        }

        void BuildPluginBar()
        {
            var wasShown = m_Ring.CurrentBar == k_PluginBar;
            m_Ring.RemoveBar(k_PluginBar);
            var groups = new List<ToolRing.Tool[]>
            {
                new[]
                {
                    new ToolRing.Tool("pluginsback", "arrow_back", "Back", () => m_Ring.Show(k_PartBar)),
                    new ToolRing.Tool("pluginadd", "add", "Add", AddPlugin),
                    new ToolRing.Tool("pluginremove", "delete", "Remove", () =>
                    {
                        m_RemovingPlugins = !m_RemovingPlugins;
                        m_Ring.SetSelected("pluginremove", m_RemovingPlugins);
                        Show(m_RemovingPlugins ? "Tap a plugin to remove it" : "Tap a plugin to turn it on or off");
                    }),
                },
            };
            var installed = new List<ToolRing.Tool>();
            var tools = new List<ToolRing.Tool>();
            foreach (var info in m_PluginStore.Plugins)
            {
                var entry = info;
                installed.Add(new ToolRing.Tool("plugin:" + entry.id, entry.enabled ? "extension" : "extension_off", entry.name,
                    () => PluginTapped(entry)));
                if (!entry.enabled || !m_LoadedPlugins.TryGetValue(entry.id, out var plugin))
                    continue;
                for (var i = 0; i < plugin.Tools.Count; i++)
                {
                    var index = i;
                    var tool = plugin.Tools[i];
                    var icon = M3Icons.Codepoints.ContainsKey(tool.Icon ?? "") ? tool.Icon : "extension";
                    tools.Add(new ToolRing.Tool($"plugintool:{entry.id}:{i}", icon, tool.Label, () => RunPluginTool(plugin, index)));
                }
            }
            if (installed.Count > 0)
                groups.Add(installed.ToArray());
            if (tools.Count > 0)
                groups.Add(tools.ToArray());
            m_Ring.AddBar(k_PluginBar, groups.ToArray());
            foreach (var info in m_PluginStore.Plugins)
                m_Ring.SetSelected("plugin:" + info.id, info.enabled);
            m_Ring.SetSelected("pluginremove", m_RemovingPlugins);
            if (wasShown)
                m_Ring.Show(k_PluginBar);
        }

        void PluginTapped(PluginInfo info)
        {
            if (m_RemovingPlugins)
            {
                m_PluginStore.Remove(info);
                m_LoadedPlugins.Remove(info.id);
                m_RemovingPlugins = false;
                Show($"Removed {info.name}");
            }
            else
            {
                info.enabled = !info.enabled;
                if (info.enabled && !LoadPlugin(info))
                    info.enabled = false;
                else if (!info.enabled)
                    m_LoadedPlugins.Remove(info.id);
                m_PluginStore.Save();
                Show(info.enabled ? $"{info.name} on" : $"{info.name} off");
            }
            BuildPluginBar();
        }

        void RunPluginTool(LuaPlugin plugin, int index)
        {
            if (!plugin.RunTool(index, out var error) && error != null)
            {
                Debug.LogWarning($"[Workshop] Plugin error: {error}");
                Show(error, 6f);
            }
            m_Dirty = true;
        }

        // Code or link: keyboard where supported, else clipboard.
        void AddPlugin()
        {
            if (m_Installing)
                return;
            if (TouchScreenKeyboard.isSupported)
            {
                m_Keyboard = TouchScreenKeyboard.Open("", TouchScreenKeyboardType.Default, false, false, false, false, "Plugin code or link");
                return;
            }
            var url = PluginStore.Resolve(GUIUtility.systemCopyBuffer);
            if (url != null)
                StartCoroutine(InstallPlugin(url));
            else
                Show("Copy a plugin code or https:// link, then tap Add");
        }

        void UpdateKeyboard()
        {
            if (m_Keyboard == null || m_Keyboard.status == TouchScreenKeyboard.Status.Visible)
                return;
            var done = m_Keyboard.status == TouchScreenKeyboard.Status.Done;
            var url = PluginStore.Resolve(m_Keyboard.text);
            m_Keyboard = null;
            if (done && url != null)
                StartCoroutine(InstallPlugin(url));
            else if (done)
                Show("That isn't a plugin code or https:// link");
        }

        System.Collections.IEnumerator InstallPlugin(string url)
        {
            m_Installing = true;
            Show("Downloading plugin…", 20f);
            string code = null, error = null;
            yield return PluginStore.Download(url, (c, e) => { code = c; error = e; });
            m_Installing = false;
            if (error != null)
            {
                Show(error, 6f);
                yield break;
            }
            var id = PluginStore.IdFor(url.Trim());
            var plugin = LuaPlugin.Load(id, code, m_Document, text => Show(text), out error);
            if (plugin == null)
            {
                Show($"Not installed: {error}", 8f);
                yield break;
            }
            var info = m_PluginStore.Add(url.Trim(), plugin.Name, code);
            m_LoadedPlugins[info.id] = plugin;
            m_RemovingPlugins = false;
            BuildPluginBar();
            m_Ring.Show(k_PluginBar);
            Show($"Added {plugin.Name}: {plugin.Tools.Count} tool(s)");
        }

        // ---------- commands ----------

        void Add(PartShape shape)
        {
            if (m_Bench == null)
            {
                Show($"Put the workbench down first: point at a table and {m_Input.SelectVerb}.");
                return;
            }
            var part = m_Document.Add(shape, WorkshopMath.FreeSpot(m_Document.Parts));
            Debug.Log($"[Workshop] Added {part.name}; {m_Document.Parts.Count} parts");
        }

        void SaveModel()
        {
            try
            {
                var fileName = CadDocument.NewSaveName();
                m_Document.SaveToFile(fileName);
                Show("Saved. Tap Open to see your saved models.");
                if (m_OpenWindow != null && m_OpenWindow.gameObject.activeSelf)
                    RefreshSaves();
            }
            catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException)
            {
                Show($"Couldn't save: {e.Message}", 6f);
            }
        }

        // Open shows the window; tapping it again closes it.
        void OpenModel()
        {
            if (m_OpenWindow.gameObject.activeSelf)
            {
                CloseOpenWindow();
                return;
            }
            m_SavesPage = 0;
            m_DeleteArmed = null;
            RefreshSaves();
            if (m_Saves.Count == 0)
            {
                Show("Nothing saved yet: tap Save first.");
                return;
            }
            m_OpenWindow.gameObject.SetActive(true);
            m_Ring.SetSelected("open", true);
        }

        void CloseOpenWindow()
        {
            m_OpenWindow.gameObject.SetActive(false);
            m_Ring.SetSelected("open", false);
        }

        void OpenSave(string fileName)
        {
            FinishPinch();
            ExitSketch();
            CancelShell();
            SetFaceTool(FaceTool.None);
            CloseOpenWindow();
            if (m_Document.LoadFromFile(fileName))
                Show("Opened. Undo brings back what was here.", 6f);
            else
                Show("That save couldn't be read.", 6f);
            m_Dirty = true;
        }

        // First tap arms it; a second within 4 s deletes for good.
        void DeleteSave(string fileName)
        {
            if (m_DeleteArmed != fileName || Time.unscaledTime > m_DeleteArmedUntil)
            {
                m_DeleteArmed = fileName;
                m_DeleteArmedUntil = Time.unscaledTime + 4f;
                Show("Tap delete again to remove this save for good.", 4f);
                RefreshSaves();
                return;
            }
            m_DeleteArmed = null;
            try
            {
                CadDocument.DeleteSave(fileName);
                Show("Save deleted.", 3f);
            }
            catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException)
            {
                Show($"Couldn't delete it: {e.Message}", 5f);
            }
            RefreshSaves();
            if (m_Saves.Count == 0)
                CloseOpenWindow();
        }

        void BuildOpenWindow()
        {
            m_OpenWindow = WorldUi.Panel("Open Window", transform, new Vector2(520f, 430f), k_PanelDistance);
            m_OpenTitle = M3.Text("Title", m_OpenWindow, "Saved models", M3Theme.Type.TitleMedium, new Vector2(0f, 180f), new Vector2(460f, 36f));
            for (var i = 0; i < k_SavesPerPage; i++)
            {
                var row = i;
                var y = 120f - i * 56f;
                var open = M3.Button($"Save {i}", m_OpenWindow, "", M3Button.Variant.Tonal, new Vector2(-36f, y),
                    () => { if (SaveAt(row, out var save)) OpenSave(save.FileName); }, width: 400f);
                var delete = M3.Button($"Delete {i}", m_OpenWindow, "", M3Button.Variant.Outlined, new Vector2(210f, y),
                    () => { if (SaveAt(row, out var save)) DeleteSave(save.FileName); }, icon: "delete", width: 56f);
                m_SaveRows.Add((open, delete));
            }
            m_SavesPrev = M3.Button("Prev", m_OpenWindow, "Newer", M3Button.Variant.Text, new Vector2(-170f, -170f),
                () => { m_SavesPage--; RefreshSaves(); }, width: 110f);
            M3.Button("Close", m_OpenWindow, "Close", M3Button.Variant.Outlined, new Vector2(0f, -170f), CloseOpenWindow, width: 120f);
            m_SavesNext = M3.Button("Next", m_OpenWindow, "Older", M3Button.Variant.Text, new Vector2(170f, -170f),
                () => { m_SavesPage++; RefreshSaves(); }, width: 110f);
            m_OpenWindow.gameObject.SetActive(false);
        }

        bool SaveAt(int row, out CadDocument.SaveInfo save)
        {
            var index = m_SavesPage * k_SavesPerPage + row;
            save = index < m_Saves.Count ? m_Saves[index] : default;
            return index < m_Saves.Count;
        }

        void RefreshSaves()
        {
            m_Saves = CadDocument.ListSaves();
            var pages = Mathf.Max(1, (m_Saves.Count + k_SavesPerPage - 1) / k_SavesPerPage);
            m_SavesPage = Mathf.Clamp(m_SavesPage, 0, pages - 1);
            m_OpenTitle.text = pages > 1 ? $"Saved models · page {m_SavesPage + 1} of {pages}" : "Saved models";
            for (var i = 0; i < m_SaveRows.Count; i++)
            {
                var (open, delete) = m_SaveRows[i];
                var shown = SaveAt(i, out var save);
                open.gameObject.SetActive(shown);
                delete.gameObject.SetActive(shown);
                if (!shown)
                    continue;
                open.Text = SaveLabel(save);
                delete.Selected = save.FileName == m_DeleteArmed && Time.unscaledTime <= m_DeleteArmedUntil;
            }
            m_SavesPrev.Interactable = m_SavesPage > 0;
            m_SavesNext.Interactable = m_SavesPage < pages - 1;
        }

        static string SaveLabel(CadDocument.SaveInfo save)
        {
            var when = save.Time.Date == System.DateTime.Today ? $"Today {save.Time:HH:mm}"
                : save.Time.Date == System.DateTime.Today.AddDays(-1) ? $"Yesterday {save.Time:HH:mm}"
                : save.Time.ToString("MMM d, HH:mm");
            var parts = save.Parts < 0 ? "unreadable" : save.Parts == 1 ? "1 part" : $"{save.Parts} parts";
            return save.IsAutosave ? $"Autosave · {when} · {parts}" : $"{when} · {parts}";
        }

        void Autosave()
        {
            if (m_Document == null)
                return;
            try
            {
                m_Document.SaveToFile(CadDocument.k_AutosaveFile);
            }
            catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Workshop] Autosave failed: {e.Message}");
            }
        }

        void OnApplicationPause(bool paused)
        {
            if (paused)
                Autosave();
        }

        void OnApplicationQuit() => Autosave();

        void UploadModel()
        {
            if (m_ModelUploading)
                return;
            if (TelemetryClient.SessionEnded)
            {
                Show("This session has ended, so models can't be uploaded to it.", 5f);
                return;
            }
            if (!TelemetryClient.CanUploadModel)
            {
                Show("Not connected to aldebaran.ink yet: check the network, then try again.", 5f);
                return;
            }
            if (Time.unscaledTime < m_ModelRetryAt)
            {
                Show($"Too many uploads: wait {Mathf.CeilToInt(m_ModelRetryAt - Time.unscaledTime)} s, then Retry.", 3f);
                return;
            }
            if (m_Document.Parts.Count == 0)
            {
                Show("Nothing to upload yet.");
                return;
            }
            var stl = CadStlExporter.ToBinaryStl(m_Document.Parts, m_PartsRoot);
            m_ModelUploading = true;
            m_Dirty = true;
            Show("Uploading model… 0%", 120f);
            TelemetryClient.UploadModel(stl,
                progress => Show($"Uploading model… {Mathf.RoundToInt(progress * 100f)}%", 120f),
                (result, message) =>
                {
                    m_ModelUploading = false;
                    m_ModelUploadFailed = result != TelemetryClient.ModelResult.Uploaded && result != TelemetryClient.ModelResult.Ended;
                    if (result == TelemetryClient.ModelResult.RateLimited)
                        m_ModelRetryAt = Time.unscaledTime + 60f;
                    m_Dirty = true;
                    if (result == TelemetryClient.ModelResult.Uploaded)
                    {
                        Show($"Uploaded{(message.Length > 0 ? $": {message}" : "")}. View it at aldebaran.ink/telemetry/{TelemetryClient.Code}", 8f);
                        Debug.Log($"[Workshop] Uploaded the model, {stl.Length} bytes");
                    }
                    else
                    {
                        var retry = m_ModelUploadFailed && result is TelemetryClient.ModelResult.Failed or TelemetryClient.ModelResult.RateLimited
                            ? " Tap Retry to try again." : "";
                        Show($"Upload failed. {message}{retry}", 8f);
                        Debug.LogWarning($"[Workshop] Model upload failed ({result}): {message}");
                    }
                });
        }

        void Export()
        {
            var path = CadStlExporter.Export(m_Document.Parts, m_PartsRoot);
            if (path == null)
            {
                Show("Nothing to export yet.");
                return;
            }
            var bytes = new System.IO.FileInfo(path).Length;
            Debug.Log($"[Workshop] Exported {m_Document.Parts.Count} parts, {(bytes - 84) / 50} triangles, to {path}");
            Show($"Saved {System.IO.Path.GetFileName(path)}", 6f);
        }

        void DeleteSelected()
        {
            var part = m_Document.Selected;
            if (part == null)
                return;
            Debug.Log($"[Workshop] Deleted {part.name}");
            m_Document.Delete(part);
        }

        void Step(Field field, int direction)
        {
            EndDialChange();
            if (m_DialField != field && field != m_TurnField)
            {
                m_DialField = field;
                m_Dirty = true;
            }
            var part = m_Document.Selected;
            if (part == null)
                return;
            m_Document.Modify(part, d => field.Set(d, field.Snap(field.Get(d) + direction * field.Step())));
        }

        // ---------- the ring and the panel ----------

        void BuildBars()
        {
            var undo = new[]
            {
                new ToolRing.Tool("undo", "undo", "Undo", () => m_Document.Undo()),
                new ToolRing.Tool("redo", "redo", "Redo", () => m_Document.Redo()),
            };
            var settings = new[]
            {
                new ToolRing.Tool("grid", "grid_on", "Grid", () =>
                {
                    CadSnap.CycleGrid();
                    m_Dirty = true;
                }),
                new ToolRing.Tool("snap", "my_location", "Snap", () =>
                {
                    CadSnap.Enabled = !CadSnap.Enabled;
                    m_Dirty = true;
                }),
            };

            m_Ring.AddBar(k_PartBar,
                undo,
                new[]
                {
                    new ToolRing.Tool("sketch", "edit", "Sketch", EnterSketch),
                    new ToolRing.Tool("extrude", "publish", "Extrude", Extrude),
                    new ToolRing.Tool("cut", "content_cut", "Cut", Cut),
                },
                new[]
                {
                    new ToolRing.Tool("box", "check_box_outline_blank", "Box", () => Add(PartShape.Box)),
                    new ToolRing.Tool("cylinder", "circle", "Cylinder", () => Add(PartShape.Cylinder)),
                    new ToolRing.Tool("sphere", "radio_button_checked", "Sphere", () => Add(PartShape.Sphere)),
                    new ToolRing.Tool("wedge", "change_history", "Wedge", () => Add(PartShape.Wedge)),
                },
                new[]
                {
                    new ToolRing.Tool("copy", "content_copy", "Copy", () => m_Document.Duplicate(m_Document.Selected)),
                    new ToolRing.Tool("color", "palette", "Color",
                        () => m_Document.Modify(m_Document.Selected, d => { d.colorIndex = (d.colorIndex + 1) % CadPart.Palette.Length; return d; })),
                    new ToolRing.Tool("delete", "delete", "Delete", DeleteSelected),
                },
                new[]
                {
                    new ToolRing.Tool("subtract", "remove_circle_outline", "Subtract", SubtractSelected),
                    new ToolRing.Tool("merge", "merge_type", "Merge", StartMerge),
                    new ToolRing.Tool("shell", "border_outer", "Shell", StartShell),
                    new ToolRing.Tool("pushpull", "aspect_ratio", "Push/pull", () => SetFaceTool(FaceTool.PushPull)),
                    new ToolRing.Tool("hole", "adjust", "Hole", () => SetFaceTool(FaceTool.Hole)),
                    new ToolRing.Tool("place at point", "move_down", "Place on", () => SetFaceTool(FaceTool.Place)),
                    new ToolRing.Tool("drop to surface", "vertical_align_bottom", "Drop", DropSelected),
                },
                new[]
                {
                    settings[0],
                    settings[1],
                    new ToolRing.Tool("bench", "open_with", "Bench", MoveBench),
                    new ToolRing.Tool("save", "save", "Save", SaveModel),
                    new ToolRing.Tool("open", "folder_open", "Open", OpenModel),
                    new ToolRing.Tool("export", "file_download", "Export", Export),
                    new ToolRing.Tool("upload", "cloud_upload", "Upload", UploadModel),
                    new ToolRing.Tool("plugins", "extension", "Plugins", () => m_Ring.Show(k_PluginBar)),
                });

            m_Ring.AddBar(k_SketchBar,
                undo,
                new[]
                {
                    new ToolRing.Tool("line", "timeline", "Line", () => PickTool(SketchTool.Line)),
                    new ToolRing.Tool("rectangle", "crop_square", "Rectangle", () => PickTool(SketchTool.Rectangle)),
                    new ToolRing.Tool("centerrect", "crop_free", "Centre rect", () => PickTool(SketchTool.CenterRectangle)),
                    new ToolRing.Tool("circletool", "radio_button_unchecked", "Circle", () => PickTool(SketchTool.Circle)),
                    new ToolRing.Tool("polygon", "hexagon", "Hexagon", () => PickTool(SketchTool.Polygon)),
                },
                new[]
                {
                    new ToolRing.Tool("plane", "place", "Origin", PickPlane),
                    new ToolRing.Tool("erase", "backspace", "Erase", () => PickTool(SketchTool.Erase)),
                },
                new[]
                {
                    new ToolRing.Tool("extrude", "publish", "Extrude", Extrude),
                    new ToolRing.Tool("cut", "content_cut", "Cut", Cut),
                    new ToolRing.Tool("clear", "layers_clear", "Clear", () => m_Document.ClearSketch()),
                },
                settings,
                new[] { new ToolRing.Tool("done", "check", "Done", ExitSketch) });

            m_Ring.AddBar(k_MergeBar,
                new[]
                {
                    new ToolRing.Tool("mergecancel", "close", "Cancel", EndMerge),
                    new ToolRing.Tool("mergedone", "check", "Done", CommitMerge),
                });

            m_Ring.AddBar(k_PickBar,
                new[]
                {
                    new ToolRing.Tool("pickcancel", "close", "Cancel", CancelDepth),
                    new ToolRing.Tool("picknext", "arrow_forward", "Next", NextStage),
                });

            m_Ring.AddBar(k_DepthBar,
                new[]
                {
                    new ToolRing.Tool("depthback", "arrow_back", "Back", BackToPicks),
                    new ToolRing.Tool("depthcancel", "close", "Cancel", CancelDepth),
                    new ToolRing.Tool("through", "height", "Through all", ThroughAll),
                    new ToolRing.Tool("depthdone", "check", "Done", CommitDepth),
                });

            m_Ring.AddBar(k_HoleBar,
                new[]
                {
                    new ToolRing.Tool("smaller", "chevron_left", "Smaller", () => StepHole(-1)),
                    new ToolRing.Tool("bigger", "chevron_right", "Bigger", () => StepHole(+1)),
                },
                new[] { new ToolRing.Tool("holedone", "check", "Done", () => SetFaceTool(FaceTool.None)) });

            m_Ring.AddBar(k_ShellBar,
                new[] { new ToolRing.Tool("shellcancel", "close", "Cancel", CancelShell) },
                new[]
                {
                    new ToolRing.Tool("thinner", "chevron_left", "Thinner", () => StepWall(-1)),
                    new ToolRing.Tool("thicker", "chevron_right", "Thicker", () => StepWall(+1)),
                },
                new[] { new ToolRing.Tool("shelldone", "check", "Done", CommitShell) });
        }

        // To the left of the ring and below it: a hint, then the selected part's numbers with -/+.
        // Sizes in dp from the panel's middle.
        void BuildPanel()
        {
            var size = new Vector2(480f, 320f);
            m_Panel = WorldUi.Panel("Workshop Panel", transform, size, k_PanelDistance);
            m_Hint = M3.Text("Hint", m_Panel, "", M3Theme.Type.BodyLarge, new Vector2(0f, 120f), new Vector2(440f, 56f));
            m_SelectedText = M3.Text("Selected", m_Panel, "", M3Theme.Type.TitleMedium, new Vector2(0f, 74f), new Vector2(440f, 32f));
            m_SessionText = M3.Text("Session", m_Panel, "", M3Theme.Type.LabelLarge, new Vector2(0f, -148f), new Vector2(440f, 24f));

            float Grid() => CadSnap.GridMm;
            float Angle() => CadSnap.AngleStep;
            var fields = new[]
            {
                new Field { Label = "Width", Get = d => d.sizeMm.x, Set = (d, v) => { d.sizeMm.x = v; return d; }, Snap = CadSnap.Size, Step = Grid },
                new Field { Label = "X", Get = d => d.positionMm.x, Set = (d, v) => { d.positionMm.x = v; return d; }, Snap = CadSnap.Length, Step = Grid },
                new Field { Label = "Depth", Get = d => d.sizeMm.z, Set = (d, v) => { d.sizeMm.z = v; return d; }, Snap = CadSnap.Size, Step = Grid },
                new Field { Label = "Y", Get = d => d.positionMm.y, Set = (d, v) => { d.positionMm.y = Mathf.Max(0f, v); return d; }, Snap = CadSnap.Length, Step = Grid },
                new Field { Label = "Height", Get = d => d.sizeMm.y, Set = (d, v) => { d.sizeMm.y = v; return d; }, Snap = CadSnap.Size, Step = Grid },
                new Field { Label = "Z", Get = d => d.positionMm.z, Set = (d, v) => { d.positionMm.z = v; return d; }, Snap = CadSnap.Length, Step = Grid },
                new Field { Label = "Turn", Get = d => d.rotationDeg.y, Set = (d, v) => { d.rotationDeg.y = v; return d; }, Snap = CadSnap.Angle, Step = Angle },
                new Field { Label = "Tilt", Get = d => d.rotationDeg.x, Set = (d, v) => { d.rotationDeg.x = v; return d; }, Snap = CadSnap.Angle, Step = Angle },
            };
            for (var i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                var x = i % 2 == 0 ? -118f : 118f;
                var y = 26f - (i / 2) * 50f;
                m_FieldLabels[field] = M3.Text($"{field.Label} Label", m_Panel, field.Label, M3Theme.Type.LabelLarge, new Vector2(x - 80f, y),
                    new Vector2(44f, 40f), alignment: TextAlignmentOptions.MidlineRight);
                if (field.Label == "H")
                    m_DialField = field;
                if (field.Label == "Turn")
                    m_TurnField = field;
                var minus = M3.Button($"{field.Label} -", m_Panel, "-", M3Button.Variant.Outlined, new Vector2(x - 28f, y), () => Step(field, -1), width: 48f);
                var value = M3.Text($"{field.Label} Value", m_Panel, "", M3Theme.Type.BodyLarge, new Vector2(x + 28f, y), new Vector2(60f, 40f));
                var plus = M3.Button($"{field.Label} +", m_Panel, "+", M3Button.Variant.Outlined, new Vector2(x + 84f, y), () => Step(field, +1), width: 48f);
                m_FieldViews.Add((field, value, minus, plus));
            }
        }

        void UpdateSessionText()
        {
            var text = TelemetryClient.Display == null ? "" : $"Session {TelemetryClient.Display}";
            if (m_SessionText != null && m_SessionText.text != text)
                m_SessionText.text = text;
        }

        void Refresh()
        {
            var part = m_Document.Selected;
            var placed = m_Bench != null;
            var sketching = m_Mode == Mode.Sketch;
            m_ClosedProfiles = SketchMath.Profiles(m_Document.Sketch).Count;

            var plane = m_Document.SketchPlane;
            m_SketchView.SetSketch(m_Document.Sketch, plane);
            if (sketching && !m_PickingPlane)
                ShowPlanePlate(plane);
            else if (!sketching)
                m_SketchPlane.SetActive(false);
            if (!m_PickingPlane)
                m_SketchView.SetOrigin(null);

            m_Ring.SetInteractable("undo", m_Document.CanUndo);
            m_Ring.SetInteractable("redo", m_Document.CanRedo);
            m_Ring.SetInteractable("sketch", placed);
            // With no sketch, in the part studio, Extrude picks a part's face and Cut drills a hole.
            var faceFallback = !sketching && placed && m_Document.Parts.Count > 0;
            m_Ring.SetInteractable("extrude", m_ClosedProfiles > 0 || faceFallback);
            m_Ring.SetInteractable("cut", (m_ClosedProfiles > 0 && m_Document.Parts.Count > 0) || faceFallback);
            foreach (var id in new[] { "box", "cylinder", "sphere", "wedge" })
                m_Ring.SetInteractable(id, placed);
            foreach (var id in new[] { "copy", "color", "delete" })
                m_Ring.SetInteractable(id, part != null);
            m_Ring.SetInteractable("bench", placed);
            m_Ring.SetInteractable("export", m_Document.Parts.Count > 0);
            m_Ring.SetInteractable("clear", m_Document.Sketch.Count > 0);
            m_Ring.SetSelected("plane", m_PickingPlane);
            foreach (var id in new[] { "line", "rectangle", "circletool" })
                m_Ring.SetInteractable(id, !m_PickingPlane);
            foreach (var id in new[] { "subtract", "shell", "drop" })
                m_Ring.SetInteractable(id, part != null);
            m_Ring.SetInteractable("pushpull", m_Document.Parts.Count > 0);
            m_Ring.SetSelected("pushpull", m_FaceTool == FaceTool.PushPull);
            m_Ring.SetSelected("place", m_FaceTool == FaceTool.Place);
            m_Ring.SetInteractable("place", part != null);
            m_Ring.SetSelected("hole", m_FaceTool == FaceTool.Hole);
            m_Ring.SetInteractable("hole", m_Document.Parts.Count > 0);
            m_Ring.SetSelected("extrude", m_FaceTool == FaceTool.ExtrudeFace);
            m_Ring.SetLabel("smaller", $"Ø{CadUnits.Mm(Mathf.Max(1f, m_HoleMm - k_HoleStepMm))}");
            m_Ring.SetLabel("bigger", $"Ø{CadUnits.Mm(m_HoleMm + k_HoleStepMm)}");
            m_Ring.SetLabel("thinner", $"{CadUnits.Mm(Mathf.Max(k_MinWallMm, m_ShellWallMm - k_WallStepMm))} mm");
            m_Ring.SetLabel("thicker", $"{CadUnits.Mm(Mathf.Min(k_MaxWallMm, m_ShellWallMm + k_WallStepMm))} mm");
            foreach (var id in new[] { "centerrect", "polygon", "erase" })
                m_Ring.SetInteractable(id, !m_PickingPlane);
            m_Ring.SetInteractable("erase", !m_PickingPlane && m_Document.Sketch.Count > 0);
            m_Ring.SetSelected("line", m_Tool == SketchTool.Line);
            m_Ring.SetSelected("rectangle", m_Tool == SketchTool.Rectangle);
            m_Ring.SetSelected("centerrect", m_Tool == SketchTool.CenterRectangle);
            m_Ring.SetSelected("circletool", m_Tool == SketchTool.Circle);
            m_Ring.SetSelected("polygon", m_Tool == SketchTool.Polygon);
            m_Ring.SetSelected("erase", m_Tool == SketchTool.Erase);
            m_Ring.SetLabel("polygon", SketchEntity.PolygonName(m_PolygonSides));
            m_Ring.SetInteractable("through", m_DepthCut);
            m_Ring.SetInteractable("depthdone", PickCount > 0);
            m_Ring.SetInteractable("picknext", PickCount > 0);
            m_Ring.SetInteractable("mergedone", m_MergePicks.Count > 0);
            m_Ring.SetInteractable("upload", !TelemetryClient.SessionEnded && !m_ModelUploading);
            m_Ring.SetLabel("upload", m_ModelUploadFailed ? "Retry" : "Upload");
            m_Ring.SetSelected("through", m_DepthCut && m_ThroughAll);
            m_Ring.SetLabel("grid", $"{CadUnits.Mm(CadSnap.GridMm)} mm");
            m_Ring.SetLabel("snap", CadSnap.Enabled ? "Snap on" : "Snap off");
            m_Ring.SetSelected("snap", CadSnap.Enabled);

            if (m_MergeStage)
                m_SelectedText.text = $"Merge: {m_MergePicks.Count + 1} parts";
            else if (m_DepthStage)
                m_SelectedText.text = m_Picking ? $"{(m_DepthCut ? "Cut" : "Extrude")}: {PickCount} picked" : $"{DepthLabel()} · {PickCount} picked";
            else if (m_ShellStage)
                m_SelectedText.text = ShellLabel();
            else if (m_FaceTool == FaceTool.Hole)
                m_SelectedText.text = $"Hole Ø{CadUnits.Mm(m_HoleMm)} mm, through";
            else if (sketching && m_PickingPlane)
                m_SelectedText.text = "Sketch: choose where";
            else if (sketching)
                m_SelectedText.text = plane.IsBench ? "Sketch on the bench" : "Sketch on a face";
            else
                m_SelectedText.text = part == null ? "Nothing selected" : part.name;
            foreach (var pair in m_FieldLabels)
                pair.Value.color = pair.Key == m_DialField ? M3Theme.Primary : M3Theme.OnSurface;
            foreach (var (field, value, minus, plus) in m_FieldViews)
            {
                value.text = part == null ? "-" : CadUnits.Mm(field.Get(part.Data));
                minus.Interactable = plus.Interactable = part != null;
            }
        }
    }

    // The demo's rules as pure functions, for the EditMode tests.
    public static class WorkshopMath
    {
        // Whether the parts form one touching group.
        public static bool AllTouch(PartData first, IReadOnlyList<PartData> others)
        {
            var group = new List<Bounds> { Grown(first) };
            var left = new List<Bounds>();
            foreach (var other in others)
                left.Add(Grown(other));
            var joined = true;
            while (left.Count > 0 && joined)
            {
                joined = false;
                for (var i = left.Count - 1; i >= 0; i--)
                {
                    if (!group.Exists(b => b.Intersects(left[i])))
                        continue;
                    group.Add(left[i]);
                    left.RemoveAt(i);
                    joined = true;
                }
            }
            return left.Count == 0;
        }

        static Bounds Grown(PartData data)
        {
            var bounds = CutMath.BoundsMm(data);
            bounds.Expand(0.5f);
            return bounds;
        }

        // How far along a ray (from origin, direction unit length) it meets the level plane at height
        // y, if it does within maxDistance and in front of the origin.
        public static bool RayToPlane(Vector3 origin, Vector3 direction, float y, float maxDistance, out float distance)
        {
            distance = 0f;
            if (Mathf.Abs(direction.y) < 1e-4f)
                return false;
            distance = (y - origin.y) / direction.y;
            return distance > 0f && distance <= maxDistance;
        }

        // A sketch plane on a part's face, from a point on it and its outward normal (bench mm and
        // space). The sketch's y axis runs along the part's up where that lies in the face (so it's up
        // on a side), else its forward (on a top or bottom), so the grid lines up with the part's
        // edges. The origin goes to the face's middle (the part's middle, projected onto the face) plus
        // whole grid steps toward the point.
        public static SketchPlane FacePlane(PartData part, Vector3 pointMm, Vector3 normal)
        {
            var n = normal.normalized;
            var turn = Quaternion.Euler(part.rotationDeg);
            var axis = Vector3.zero;
            foreach (var candidate in new[] { turn * Vector3.up, turn * Vector3.forward, turn * Vector3.right })
            {
                if (Mathf.Abs(Vector3.Dot(candidate, n)) < 0.1f)
                {
                    axis = Vector3.ProjectOnPlane(candidate, n).normalized;
                    break;
                }
            }
            if (axis.sqrMagnitude < 0.5f)
            {
                // A curved or slanted face: any direction in it.
                axis = Vector3.ProjectOnPlane(Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.forward, n).normalized;
            }
            var rotation = Quaternion.LookRotation(axis, n);

            var middle = part.positionMm + turn * Vector3.up * (part.sizeMm.y * 0.5f);
            var faceMiddle = middle - n * Vector3.Dot(middle - pointMm, n);
            var offset = Quaternion.Inverse(rotation) * (pointMm - faceMiddle);
            var origin = faceMiddle + rotation * new Vector3(CadSnap.Length(offset.x), 0f, CadSnap.Length(offset.z));
            return new SketchPlane { originMm = origin, rotation = rotation };
        }

        // "top", "bottom" or "side", from the face's outward normal.
        public static string FaceName(PartData part, Vector3 normal)
        {
            var up = Vector3.Dot(normal.normalized, Quaternion.Euler(part.rotationDeg) * Vector3.up);
            return up > 0.9f ? "top" : up < -0.9f ? "bottom" : "side";
        }

        // Whether a part's top is flat and level, so a sketch can sit on it.
        public static bool HasLevelTop(PartData data) =>
            data.shape is PartShape.Box or PartShape.Cylinder or PartShape.Extrusion &&
            Mathf.Approximately(Mathf.Repeat(data.rotationDeg.x, 360f), 0f) && Mathf.Approximately(Mathf.Repeat(data.rotationDeg.z, 360f), 0f);

        // Where a dragged part goes: moved by the hand's travel across the bench, snapped on X and Z,
        // keeping its height.
        public static Vector3 DragTarget(Vector3 partStartMm, Vector3 handStartMm, Vector3 handNowMm)
        {
            var moved = partStartMm + (handNowMm - handStartMm);
            return new Vector3(CadSnap.Length(moved.x), partStartMm.y, CadSnap.Length(moved.z));
        }

        // Where a ray meets the plane that holds the line through point along direction (unit) and
        // faces the viewer as squarely as it can: for dragging along the line. False if the viewer is
        // on the line, or the ray runs along the plane or away from it.
        public static bool RayToLinePlane(Vector3 point, Vector3 direction, Vector3 viewer, Vector3 rayOrigin, Vector3 rayDirection, out Vector3 hit)
        {
            hit = point;
            var toViewer = viewer - point;
            var facing = toViewer - direction * Vector3.Dot(toViewer, direction);
            if (facing.sqrMagnitude < 1f)
                return false;
            facing.Normalize();
            var across = Vector3.Dot(rayDirection, facing);
            if (Mathf.Abs(across) < 1e-3f)
                return false;
            var t = Vector3.Dot(point - rayOrigin, facing) / across;
            if (t <= 0f)
                return false;
            hit = rayOrigin + rayDirection * t;
            return true;
        }

        // Hollows a box, cylinder or extruded shape, open at the top (FaceMath.TryShell for others).
        public static bool TryShell(PartData part, float wallMm, out PartData shelled) =>
            FaceMath.TryShell(part, wallMm, FaceMath.Bit(PartFace.Top), out shelled);

        // The height (positionMm.y) that sets a part down: its bottom on the highest part under it (one
        // it overlaps from above, seen from above), or on the bench.
        public static float DropY(PartData part, IEnumerable<PartData> others)
        {
            var bounds = CutMath.BoundsMm(part);
            var floor = 0f;
            foreach (var other in others)
            {
                var o = CutMath.BoundsMm(other);
                if (o.max.x <= bounds.min.x || o.min.x >= bounds.max.x || o.max.z <= bounds.min.z || o.min.z >= bounds.max.z)
                    continue;
                if (o.center.y >= bounds.center.y)
                    continue; // above it
                floor = Mathf.Max(floor, o.max.y);
            }
            return part.positionMm.y + floor - bounds.min.y;
        }

        // A spot for a new part: the bench's middle, or rings out from it, at least 40 mm from any
        // other part's middle.
        public static Vector3 FreeSpot(IReadOnlyList<CadPart> parts)
        {
            var taken = new List<Vector3>(parts.Count);
            foreach (var part in parts)
                taken.Add(part.Data.positionMm);
            return FreeSpot(taken);
        }

        public static Vector3 FreeSpot(IReadOnlyList<Vector3> taken)
        {
            for (var ring = 0; ring < 6; ring++)
            {
                var count = Mathf.Max(1, ring * 6);
                for (var i = 0; i < count; i++)
                {
                    var angle = i * Mathf.PI * 2f / count;
                    var candidate = ring == 0 ? Vector3.zero : new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * ring * 50f;
                    var free = true;
                    foreach (var p in taken)
                    {
                        if (new Vector2(p.x - candidate.x, p.z - candidate.z).magnitude < 40f)
                        {
                            free = false;
                            break;
                        }
                    }
                    if (free)
                        return candidate;
                }
            }
            return Vector3.zero;
        }
    }
}
