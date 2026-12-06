using System;
using System.Collections.Generic;
using CardboardXR.Hands;
using CardboardXR.Stereo;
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
    //     Delete | Grid, Snap, Bench, Export. Point at a part and pinch to select it, holding the pinch
    //     to slide it; or pinch with the fingers on or next to a part to move it by hand. Moves snap to
    //     the grid. The selected part has handles (PartHandles): arrows for width, depth and height,
    //     a corner cube to scale it all, and a knob on a ring to turn it; touch one and squeeze, or
    //     point at one and select, then drag. Until the bench is down a card says to place it, with
    //     its outline where it would go (BenchGuide).
    //   - Sketch: Undo/Redo | Line, Rectangle, Circle | Origin | Extrude, Cut, Clear | Grid, Snap |
    //     Done. A new sketch goes where the next pinch points: on the bench, or on a flat face of a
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
        SketchKind m_Tool = SketchKind.Rectangle;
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

            m_Guide = new GameObject("Bench Guide").AddComponent<BenchGuide>();
            m_Guide.transform.SetParent(transform, false);
            m_Guide.Init(head, m_LineMaterial, m_GridMaterial);

            m_Input.Handler = this;

            m_Ring = new GameObject("Tool Ring").AddComponent<ToolRing>();
            m_Ring.transform.SetParent(transform, false);
            m_Ring.Init(head, m_GridMaterial);
            BuildBars();
            m_Ring.Show(k_PartBar);

            BuildPanel();
            m_Ring.Attach(m_Panel, k_PanelYaw, k_PanelPitch, k_PanelDistance);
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
            m_Guide.Hide();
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
            if (hand != m_Hand && (m_Dragged != null || m_SketchPinch || m_InGrace || m_HandleDrag))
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

            if (m_Mode == Mode.Sketch)
                return m_PickingPlane ? PickPlaneClick() : SketchClick();

            if (TryBeginHandleDrag(hand, gazeTarget))
                return true;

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
            if (looked != null)
            {
                m_Document.Select(looked);
                Debug.Log($"[Workshop] Selected {looked.name}");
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

        // The fingers opened or the hand was lost. Opened: a part being moved stays where it got to,
        // and a shape being dragged out ends where the pointer last was. Lost, in the middle of a drag:
        // that's held for k_LostGraceSeconds, in case the hand comes back still pinched (Core sees
        // that as a new pinch, which carries the drag on), since the tracker often drops a hand for a
        // moment, especially near the camera's edges.
        public void EndSelect(Hand hand, bool lost)
        {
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
            SketchRelease();
            EndHandleDrag();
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

        void PickTool(SketchKind tool)
        {
            CancelEntity();
            m_Tool = tool;
            m_Dirty = true;
        }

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
            var entity = new SketchEntity(m_Tool, m_Origin, m_Cursor);
            m_SketchView.SetPreview(null);
            if (entity.IsDegenerate)
            {
                CancelEntity();
                return;
            }
            m_Document.AddSketch(entity);
            Debug.Log($"[Workshop] Drew a {m_Tool.ToString().ToLowerInvariant()}, {entity.Describe()}; {m_Document.Sketch.Count} in the sketch");
            if (m_Tool == SketchKind.Line && !m_CursorOnPoint)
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

            m_Cursor = SketchMath.Snap(hit, m_Document.Sketch, k_SnapReachMm, out m_CursorOnPoint);
            m_SketchView.SetOrigin(m_HasOrigin ? m_Origin : null);
            string label;
            if (m_HasOrigin)
            {
                var entity = new SketchEntity(m_Tool, m_Origin, m_Cursor);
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

        void Extrude()
        {
            var made = m_Document.Extrude(k_ExtrudeMm);
            if (made.Count == 0)
            {
                Show("Draw a closed shape first: a rectangle, a circle, or lines that join up into a loop.");
                return;
            }
            Debug.Log($"[Workshop] Extruded {made.Count} profiles {CadUnits.Mm(k_ExtrudeMm)} mm; {m_Document.Parts.Count} parts");
            ExitSketch();
            Show($"Extruded {made.Count} {(made.Count == 1 ? "shape" : "shapes")} {CadUnits.Mm(k_ExtrudeMm)} mm. Use H to change the height.", 5f);
        }

        void Cut()
        {
            var started = Time.realtimeSinceStartup;
            var cut = m_Document.Cut();
            if (cut == 0)
            {
                Show(m_ClosedProfiles == 0
                    ? "Draw a closed shape first: a rectangle, a circle, or lines that join up into a loop."
                    : "Nothing to cut: draw the shape over a part.");
                return;
            }
            var through = m_Document.SketchPlane.IsBench ? "up through everything" : "into the face, all the way through";
            Debug.Log($"[Workshop] Cut {cut} parts {through} in {(Time.realtimeSinceStartup - started) * 1000f:F0} ms");
            ExitSketch();
            Show($"Cut {(cut == 1 ? "1 part" : $"{cut} parts")} {through}. Undo to put it back.", 5f);
        }

        // ---------- buttons and the dial ----------

        // Undo and redo anywhere; confirm finishes (or, with nothing being drawn, leaves) the sketch;
        // cancel drops what's being drawn, leaves the sketch, or clears the selection.
        void UpdateButtons()
        {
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
                else if (m_Tool == SketchKind.Line)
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
                : m_Bench != null && m_Mode == Mode.Part && m_Dragged == null ? m_Document.Selected : null;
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
            if (m_Dragged == null && !m_SketchPinch && !m_InGrace && !m_HandleDrag)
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
            UpdateSketch();
            UpdateButtons();
            UpdateDial();

            m_Selection.Part = m_Document.Selected;
            UpdateHandles();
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
            if (m_Mode == Mode.Sketch)
            {
                if (m_PickingPlane)
                    return "Point at the bench or a flat face of a part and pinch: the sketch goes there, with its origin where you pinch.";
                if (m_HasOrigin)
                {
                    return m_Tool == SketchKind.Line
                        ? "Point at the end and pinch. Lines carry on from there; pinch the same point again to stop."
                        : "Point to size it and pinch to finish. Pinch the origin again to cancel.";
                }
                var draw = m_Tool switch
                {
                    SketchKind.Line => "Point with your hand and pinch to place the line's start.",
                    SketchKind.Rectangle => "Point with your hand and pinch to place the rectangle's first corner.",
                    _ => "Point with your hand and pinch to place the circle's centre.",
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
                : $"Point at a part and {verb} to select it, or touch it. Its arrows resize it and its ring turns it.";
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
                    settings[0],
                    settings[1],
                    new ToolRing.Tool("bench", "open_with", "Bench", MoveBench),
                    new ToolRing.Tool("export", "file_download", "Export", Export),
                });

            m_Ring.AddBar(k_SketchBar,
                undo,
                new[]
                {
                    new ToolRing.Tool("line", "timeline", "Line", () => PickTool(SketchKind.Line)),
                    new ToolRing.Tool("rectangle", "crop_square", "Rectangle", () => PickTool(SketchKind.Rectangle)),
                    new ToolRing.Tool("circletool", "radio_button_unchecked", "Circle", () => PickTool(SketchKind.Circle)),
                },
                new[] { new ToolRing.Tool("plane", "place", "Origin", PickPlane) },
                new[]
                {
                    new ToolRing.Tool("extrude", "publish", "Extrude", Extrude),
                    new ToolRing.Tool("cut", "content_cut", "Cut", Cut),
                    new ToolRing.Tool("clear", "layers_clear", "Clear", () => m_Document.ClearSketch()),
                },
                settings,
                new[] { new ToolRing.Tool("done", "check", "Done", ExitSketch) });
        }

        // To the left of the ring and below it: a hint, then the selected part's numbers with -/+.
        // Sizes in dp from the panel's middle.
        void BuildPanel()
        {
            var size = new Vector2(480f, 320f);
            m_Panel = WorldUi.Panel("Workshop Panel", transform, size, k_PanelDistance);
            m_Hint = M3.Text("Hint", m_Panel, "", M3Theme.Type.BodyLarge, new Vector2(0f, 120f), new Vector2(440f, 56f));
            m_SelectedText = M3.Text("Selected", m_Panel, "", M3Theme.Type.TitleMedium, new Vector2(0f, 74f), new Vector2(440f, 32f));

            float Grid() => CadSnap.GridMm;
            float Angle() => CadSnap.AngleStep;
            var fields = new[]
            {
                new Field { Label = "W", Get = d => d.sizeMm.x, Set = (d, v) => { d.sizeMm.x = v; return d; }, Snap = CadSnap.Size, Step = Grid },
                new Field { Label = "X", Get = d => d.positionMm.x, Set = (d, v) => { d.positionMm.x = v; return d; }, Snap = CadSnap.Length, Step = Grid },
                new Field { Label = "D", Get = d => d.sizeMm.z, Set = (d, v) => { d.sizeMm.z = v; return d; }, Snap = CadSnap.Size, Step = Grid },
                new Field { Label = "Y", Get = d => d.positionMm.y, Set = (d, v) => { d.positionMm.y = Mathf.Max(0f, v); return d; }, Snap = CadSnap.Length, Step = Grid },
                new Field { Label = "H", Get = d => d.sizeMm.y, Set = (d, v) => { d.sizeMm.y = v; return d; }, Snap = CadSnap.Size, Step = Grid },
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
            m_Ring.SetInteractable("extrude", m_ClosedProfiles > 0);
            m_Ring.SetInteractable("cut", m_ClosedProfiles > 0 && m_Document.Parts.Count > 0);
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
            m_Ring.SetSelected("line", m_Tool == SketchKind.Line);
            m_Ring.SetSelected("rectangle", m_Tool == SketchKind.Rectangle);
            m_Ring.SetSelected("circletool", m_Tool == SketchKind.Circle);
            m_Ring.SetLabel("grid", $"{CadUnits.Mm(CadSnap.GridMm)} mm");
            m_Ring.SetLabel("snap", CadSnap.Enabled ? "Snap on" : "Snap off");
            m_Ring.SetSelected("snap", CadSnap.Enabled);

            if (sketching && m_PickingPlane)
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
