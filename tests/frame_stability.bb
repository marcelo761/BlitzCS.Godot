Graphics3D 640, 480, 32, 2
SetBuffer BackBuffer()

Collisions 1,2,2,2
CheckFloor()
cam = CreateCamera()
CameraClsColor cam, 60, 120, 200
CameraRange cam, 0.1, 100
PositionEntity cam, 0, 0, -4

cube = CreateCube()
EntityFX cube, 1
EntityColor cube, 180, 160, 140
PositionEntity cube, 0, 0, 0

; Isolated orthographic overlay camera (same pattern as multi-pass 2D-over-3D overlays)
ocam = CreateCamera()
CameraProjMode ocam, 2
CameraClsMode ocam, 0, 0
CameraRange ocam, 0.1, 10
PositionEntity ocam, 0, 0, 10000

quad = CreateMesh(ocam)
surf = CreateSurface(quad)
v0 = AddVertex(surf, -1, 1, 1, 0, 0)
v1 = AddVertex(surf, 1, 1, 1, 1, 0)
v2 = AddVertex(surf, 1, -1, 1, 1, 1)
v3 = AddVertex(surf, -1, -1, 1, 0, 1)
AddTriangle surf, v0, v1, v2
AddTriangle surf, v0, v2, v3
EntityFX quad, 1
HideEntity quad

; --- Part A: Ortho Multiply & Additive blend over 3D ---
; Flip 1: Baseline 3D (no overlay)
CameraProjMode cam, 1
CameraProjMode ocam, 0
RenderWorld
Flip

; Flip 2: Multiply white alpha=1.0 (neutral)
ShowEntity quad
EntityBlend quad, 2
EntityColor quad, 255, 255, 255
EntityAlpha quad, 1.0
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; Flip 3: Multiply white alpha=0.5 (neutral)
EntityBlend quad, 2
EntityColor quad, 255, 255, 255
EntityAlpha quad, 0.5
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; Flip 4: Multiply 50% gray alpha=1.0 (~50% brightness)
EntityBlend quad, 2
EntityColor quad, 128, 128, 128
EntityAlpha quad, 1.0
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; Flip 5: Multiply black alpha=0.5 (~50% brightness; catches alpha-ignoring Multiply!)
EntityBlend quad, 2
EntityColor quad, 0, 0, 0
EntityAlpha quad, 0.5
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; Flip 6: Additive black alpha=1.0 (neutral)
EntityBlend quad, 3
EntityColor quad, 0, 0, 0
EntityAlpha quad, 1.0
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; Flip 7: Additive red(100,0,0) alpha=0.5 (+50 R only)
EntityBlend quad, 3
EntityColor quad, 100, 0, 0
EntityAlpha quad, 0.5
CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
Flip

; --- Part B: Presentation boundary under mid-frame CopyRect + Delay before HUD & Flip ---
HideEntity quad
CameraProjMode ocam, 0
CameraProjMode cam, 1
CameraClsColor cam, 40, 80, 160
EntityColor cube, 200, 100, 60
blurTex = CreateTexture(512, 512, 1)

; Flips 8..12: Each frame renders 3D, runs CopyRect readback, sleeps 60ms (yielding mid-frame),
; draws a bright green HUD strip at top, then Flips. No presented tick may ever miss the HUD!
For f = 1 To 5
    TurnEntity cube, 0, 10, 0
    RenderWorld
    CopyRect 0, 0, 512, 480, 0, 0, BackBuffer(), TextureBuffer(blurTex)
    If f Mod 2 = 1 Then AntiAlias 1 Else AntiAlias 0
    Delay 60
    Color 0, 240, 0
    Rect 0, 0, 640, 80, 1
    Flip
Next
FreeTexture blurTex

; --- Part C: 3D -> 2D Menu (no Cls, then Cls) -> 3D re-entry ---
ClearWorld
; Flip 13: Pure 2D frame WITHOUT Cls (must clear to black, zero stale 3D, zero #4D4D4D gray)
Color 255, 255, 255
Text 16, 440, "menu-2d"
Flip

; Flip 14: Pure 2D frame WITH Cls + blue panel
ClsColor 0, 0, 0
Cls
Color 20, 60, 200
Rect 100, 100, 200, 150, 1
Flip

; Flip 15: Re-enter 3D with green background
CheckFloor()
cam = CreateCamera()
PositionEntity cam,0,0,-4
cube = CreateCube()
EntityFX cube,1
CameraClsColor cam, 30, 180, 60
EntityColor cube, 255, 255, 0
RenderWorld
Flip

; Two-pass gamma with a transient solid additive texture, alternating menu and scene.
ocam = CreateCamera()
CameraProjMode ocam, 2
CameraClsMode ocam, 0, 0
CameraRange ocam, 1, 10
PositionEntity ocam, 0, 0, 10000

quad = CreateMesh(ocam)
surf = CreateSurface(quad)
; Legacy screen-aligned UVs include a half texel in a padded render target.
u0# = 192.5/1024.0
u1# = 832.5/1024.0
t0# = 272.5/1024.0
t1# = 752.5/1024.0
v0 = AddVertex(surf, -1, 0.75, 1, u0,t0)
v1 = AddVertex(surf, 1, 0.75, 1, u1,t0)
v2 = AddVertex(surf, 1, -0.75, 1, u1,t1)
v3 = AddVertex(surf, -1, -0.75, 1, u0,t1)
AddTriangle surf, v0, v1, v2
AddTriangle surf, v0, v2, v3
EntityFX quad, 1
PositionEntity quad,0,0,1
screenTex = CreateTexture(1024,1024,257)
levelTex = CreateTexture(8,8)
TextureBlend levelTex,3
EntityTexture quad,screenTex,0,0
EntityTexture quad,levelTex,0,1
HideEntity cube
CameraProjMode cam,0
For pass = 0 To 3
    CameraProjMode ocam,0
    If (pass Mod 2) = 0 Then
        Color 40,80,120
        Rect 50,50,540,380,1
    Else
        CameraProjMode cam,1
        CameraClsColor cam,120,80,40
        RenderWorld
        CameraProjMode cam,0
    EndIf
    Color 255,255,255
    Rect 100,100,1,100,1
    Rect 200,100,100,1,1
    CopyRect 0,0,640,480,192,272,BackBuffer(),TextureBuffer(screenTex)
    ClsColor 0,0,0
    Cls
    CameraProjMode ocam,2
    EntityBlend quad,1
    EntityAlpha quad,1
    RenderWorld
    If pass < 2 Then
        SetBuffer TextureBuffer(levelTex)
        ClsColor 128,128,128
        Cls
        SetBuffer BackBuffer()
        EntityBlend quad,2
    Else
        EntityBlend quad,3
        EntityAlpha quad,0.5
    EndIf
    RenderWorld
    SetBuffer TextureBuffer(levelTex)
    ClsColor 0,0,0
    Cls
    SetBuffer BackBuffer()
    Flip
Next

; A previously edited texture forces the software CopyRect path. Compare
; glyph positions with the direct DrawString frame, including centered text.
WritePixel 0,0,$FF123456,TextureBuffer(screenTex)
font = LoadFont("Courier New",13)
SetFont font
label$ = "Text layout 0123456789 WWW iii 0123456789"
For level = 0 To 2
    CameraProjMode ocam,0
    ClsColor 0,0,0
    Cls
    Color 255,255,255
    Text 40,60,label$
    Text 320,130,label$,1,0
    If level > 0 Then
        CopyRect 0,0,640,480,192,272,BackBuffer(),TextureBuffer(screenTex)
        Cls
        CameraProjMode ocam,2
        EntityAlpha quad,1
        EntityBlend quad,1
        RenderWorld
        If level = 1 Then
            SetBuffer TextureBuffer(levelTex)
            ClsColor 245,245,245
            Cls
            SetBuffer BackBuffer()
            EntityBlend quad,2
        Else
            EntityBlend quad,3
            EntityAlpha quad,0.04
        EndIf
        RenderWorld
        SetBuffer TextureBuffer(levelTex)
        ClsColor 0,0,0
        Cls
        SetBuffer BackBuffer()
    EndIf
    Flip
Next
Flip
Print "Godot frame stability checks passed"
End

Function CheckFloor()
    floorMesh = CreateCube()
    ScaleEntity floorMesh,5,1,5
    EntityType floorMesh,2
    body = CreatePivot()
    EntityRadius body,0.5
    PositionEntity body,0,2,0
    EntityType body,1
    ResetEntity body
    For tick = 1 To 71
        TranslateEntity body,0,-0.05,0
        UpdateWorld
    Next
    If CountCollisions(body) = 0 Or EntityY(body) < 1.4 Then RuntimeError "Floor collision lost"
    FreeEntity body
    FreeEntity floorMesh
End Function
