; GPU regressions for the Godot host (run with a real display, e.g. headless gamescope).
; 1. AntiAlias must not disable the GPU BackBuffer -> TextureBuffer copy path.
; 2. That copy includes 2D already drawn on the back buffer.
; 3. CopyEntity clones share geometry but keep their own colors.
Graphics3D 320, 240, 32, 2
SetBuffer BackBuffer()
AntiAlias 1

cam = CreateCamera()
CameraClsColor cam, 30, 30, 30
CameraRange cam, 0.1, 100
PositionEntity cam, 0, 0, -5

source = CreateCube()
EntityFX source, 1
EntityColor source, 255, 255, 255
ScaleEntity source, 0.6, 0.6, 0.6
copyL = CopyEntity(source)
copyR = CopyEntity(source)
PositionEntity copyL, -2.5, 0, 0
PositionEntity copyR, 2.5, 0, 0
EntityColor copyL, 255, 0, 0
EntityColor copyR, 0, 255, 0

tex = CreateTexture(320, 240)
For frame = 1 To 3
    RenderWorld
    Color 255, 255, 0
    Rect 0, 0, 20, 20, 1
    CopyRect 0, 0, 320, 240, 0, 0, BackBuffer(), TextureBuffer(tex)
    Flip
Next

LockBuffer TextureBuffer(tex)
overlay = ReadPixelFast(10, 10, TextureBuffer(tex)) And $FFFFFF
middle = ReadPixelFast(160, 120, TextureBuffer(tex)) And $FFFFFF
leftPx = ReadPixelFast(80, 120, TextureBuffer(tex)) And $FFFFFF
rightPx = ReadPixelFast(240, 120, TextureBuffer(tex)) And $FFFFFF
background = ReadPixelFast(160, 20, TextureBuffer(tex)) And $FFFFFF
UnlockBuffer TextureBuffer(tex)

Expect overlay, $FFFF00, "CopyRect lost pending 2D"
Expect middle, $FFFFFF, "Source cube changed by its copies"
Expect leftPx, $FF0000, "Left copy color"
Expect rightPx, $00FF00, "Right copy color"
Expect background, $1E1E1E, "Background color"

; A partial 3D copy must preserve the pixels outside the destination rectangle.
patchTex = CreateTexture(32, 32)
patchBuffer = TextureBuffer(patchTex)
WritePixel 31, 31, $FFFF00FF, patchBuffer
RenderWorld
CopyRect 0, 0, 12, 12, 4, 4, BackBuffer(), patchBuffer
Expect ReadPixel(31, 31, patchBuffer) And $FFFFFF, $FF00FF, "Partial 3D copy erased untouched pixels"

; A small camera's render target must preserve its latest pixels across a CPU write.
CameraViewport cam, 0, 0, 32, 32
CameraClsColor cam, 12, 34, 56
RenderWorld
CopyRect 0, 0, 32, 32, 0, 0, BackBuffer(), patchBuffer
WritePixel 31, 31, $FFFF00FF, patchBuffer
Expect ReadPixel(0, 0, patchBuffer) And $FFFFFF, $0C2238, "CPU write discarded camera target pixels"
Expect ReadPixel(31, 31, patchBuffer) And $FFFFFF, $FF00FF, "CPU write to camera target lost"

; Read back an embedded image after its private CPU pixels have been released.
model = LoadMesh("textured.b3d")
mat = GetSurfaceBrush(GetSurface(model,1))
embedded = GetBrushTexture(mat)
reference = LoadTexture("GFX/tiny.dc")
For x = 0 To 3
    For y = 0 To 3
        If ReadPixel(x,y,TextureBuffer(embedded)) <> ReadPixel(x,y,TextureBuffer(reference)) Then RuntimeError "Model texture readback mismatch"
    Next
Next
FreeEntity model
HideEntity source
HideEntity copyL
HideEntity copyR
CameraViewport cam, 0, 0, 320, 240
lightmapped = LoadMesh("lightmap_uv2.b3d")
EntityFX lightmapped, 17
RenderWorld
CopyRect 0, 0, 320, 240, 0, 0, BackBuffer(), TextureBuffer(tex)
; Read before Flip, while the source viewport and its blit are pending.
Expect ReadPixel(160, 120, TextureBuffer(tex)) And $FFFFFF, $0000FF, "B3D lightmap did not use UV2"

; The two copies share a source viewport but must capture different backbuffers.
firstCopy = CreateTexture(320, 240)
secondCopy = CreateTexture(320, 240)
ClsColor 220, 20, 20
Cls
CopyRect 0, 0, 320, 240, 0, 0, BackBuffer(), TextureBuffer(firstCopy)
ClsColor 20, 20, 220
Cls
CopyRect 0, 0, 320, 240, 0, 0, BackBuffer(), TextureBuffer(secondCopy)
Flip
Expect ReadPixel(160, 120, TextureBuffer(firstCopy)) And $FFFFFF, $DC1414, "Earlier copy picked up a later frame"
Expect ReadPixel(160, 120, TextureBuffer(secondCopy)) And $FFFFFF, $1414DC, "Later copy lost its source"

; Render the last capture into its own center over a new camera background.
HideEntity lightmapped
ocam = CreateCamera()
CameraRange ocam, 0.1, 10
CameraZoom ocam, 0.1
PositionEntity ocam, 0, 0, 10000
CameraClsMode ocam, 0, 0
quad = CreateMesh(ocam)
surf = CreateSurface(quad)
v0 = AddVertex(surf, -0.5, 0.375, 1, 0, 0)
v1 = AddVertex(surf, 0.5, 0.375, 1, 1, 0)
v2 = AddVertex(surf, 0.5, -0.375, 1, 1, 1)
v3 = AddVertex(surf, -0.5, -0.375, 1, 0, 1)
AddTriangle surf, v0, v1, v2
AddTriangle surf, v0, v2, v3
EntityFX quad, 1
EntityTexture quad, firstCopy
For frame = 1 To 3
    CameraClsColor cam, 0, 60 * frame, 0
    CameraProjMode cam, 1 : CameraProjMode ocam, 0 : RenderWorld
    CameraProjMode cam, 0 : CameraProjMode ocam, 2 : RenderWorld
    CopyRect 0, 0, 320, 240, 0, 0, BackBuffer(), TextureBuffer(firstCopy)
    Flip
Next
Expect ReadPixel(160, 120, TextureBuffer(firstCopy)) And $FFFFFF, $DC1414, "Previous capture lost in feedback"
Expect ReadPixel(220, 120, TextureBuffer(firstCopy)) And $FFFFFF, $007800, "Feedback sampled the wrong frame"
Expect ReadPixel(10, 10, TextureBuffer(firstCopy)) And $FFFFFF, $00B400, "Current camera background lost"

Print "Godot GPU copy checks passed"
End

Function Expect(actual, expected, label$)
    For shift = 0 To 16 Step 8
        If Abs(((actual Shr shift) And 255) - ((expected Shr shift) And 255)) > 2 Then
            RuntimeError label$ + ": " + Hex(actual) + " expected " + Hex(expected)
        EndIf
    Next
End Function
