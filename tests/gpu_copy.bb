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
Print "Godot GPU copy checks passed"
End

Function Expect(actual, expected, label$)
    For shift = 0 To 16 Step 8
        If Abs(((actual Shr shift) And 255) - ((expected Shr shift) And 255)) > 2 Then
            RuntimeError label$ + ": " + Hex(actual) + " expected " + Hex(expected)
        EndIf
    Next
End Function
