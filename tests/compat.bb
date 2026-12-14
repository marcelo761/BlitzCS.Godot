Graphics3D 400, 300, 32, 2
SetBuffer BackBuffer()

; 1. Cross-platform Win32 / platform compatibility shims
appdir$ = SystemProperty("appdir")
If Len(appdir$) = 0 Then RuntimeError "SystemProperty(appdir) returned empty"
desk = api_GetDesktopWindow()
If desk = 0 Then RuntimeError "api_GetDesktopWindow returned 0"
rectBank = CreateBank(16)
If api_GetClientRect(desk, rectBank) = 0 Then RuntimeError "api_GetClientRect failed"
If PeekInt(rectBank, 8) <= 0 Or PeekInt(rectBank, 12) <= 0 Then RuntimeError "Invalid client rect"
FreeBank rectBank

; Same pattern as SCP:CB: a Type instance passed to a buffer* parameter.
mem.MEMORYSTATUS = New MEMORYSTATUS
mem\dwLength = 32
GlobalMemoryStatus mem
; Values are unsigned 32-bit and saturate on machines with 4 GiB or more.
If mem\dwTotalPhys = 0 Then RuntimeError "GlobalMemoryStatus reported 0 total memory"
Delete mem

wl = api_SetWindowLong(desk, -16, 0)
wp = api_SetWindowPos(desk, 0, 0, 0, 400, 300, 0)
If Windowed3D() <> 1 Then RuntimeError "Windowed3D failed"

; 2. Nonstandard image extension (JPEG data saved as .dc)
imgDc = LoadImage("GFX\tiny.dc")
If imgDc = 0 Then RuntimeError "LoadImage failed on nonstandard .dc JPEG"
If ImageWidth(imgDc) <> 4 Or ImageHeight(imgDc) <> 4 Then RuntimeError "Unexpected .dc image dimensions"
FreeImage imgDc

texDc = LoadTexture("GFX\tiny.dc", 1)
If texDc = 0 Then RuntimeError "LoadTexture failed on nonstandard .dc JPEG"
FreeTexture texDc

; 3. Degenerate CameraRange (far <= near must not throw)
cam = CreateCamera()
CameraRange cam, 0.05, 0.0
CameraRange cam, 0.05, 100.0
PositionEntity cam, 0, 0, -5

; 4. >256 distinct-material surfaces on one mesh (spillover past Godot MAX_MESH_SURFACES=256)
bigMesh = CreateMesh()
For i = 0 To 269
    b = CreateBrush(i Mod 256, (i * 3) Mod 256, (i * 7) Mod 256)
    s = CreateSurface(bigMesh, b)
    v0 = AddVertex(s, -0.5, -0.5, 0)
    v1 = AddVertex(s, 0.5, -0.5, 0)
    v2 = AddVertex(s, 0.0, 0.5, 0)
    AddTriangle s, v0, v1, v2
    FreeBrush b
Next
If CountSurfaces(bigMesh) <> 270 Then RuntimeError "Expected 270 surfaces"
RenderWorld
Flip
FreeEntity bigMesh

; 5. Offscreen ImageBuffer + TextureBuffer + Font + CopyRect + Pixel access
img = CreateImage(64, 32)
SetBuffer ImageBuffer(img)
ClsColor 10, 20, 30
Cls
Color 250, 120, 40
Rect 4, 4, 20, 10, 1
fnt = LoadFont("Courier New", 14)
If fnt <> 0 Then
    SetFont fnt
    Text 2, 16, "OK"
    FreeFont fnt
EndIf
LockBuffer ImageBuffer(img)
px = ReadPixelFast(10, 8, ImageBuffer(img))
UnlockBuffer ImageBuffer(img)
If (px And $FFFFFF) <> $FA7828 Then RuntimeError "Offscreen Rect pixel mismatch"

tex = CreateTexture(64, 32, 1)
CopyRect 0, 0, 64, 32, 0, 0, ImageBuffer(img), TextureBuffer(tex)
LockBuffer TextureBuffer(tex)
tpx = ReadPixelFast(10, 8, TextureBuffer(tex))
UnlockBuffer TextureBuffer(tex)
If (tpx And $FFFFFF) <> $FA7828 Then RuntimeError "CopyRect to TextureBuffer pixel mismatch"
SetBuffer BackBuffer()
FreeTexture tex
FreeImage img

; 6. ZlibWapi zip archive roundtrip
z = ZlibWapi_ZipOpen("compat_test.zip", 0)
If z = 0 Then RuntimeError "ZlibWapi_ZipOpen failed"
ZlibWapi_ZipClose z, ""
u = ZlibWapi_UnzOpen("compat_test.zip")
If u = 0 Then RuntimeError "ZlibWapi_UnzOpen failed"
ZlibWapi_UnzClose u
DeleteFile "compat_test.zip"

Flip
Print "Godot compat checks passed"
End

Type MEMORYSTATUS
    Field dwLength%, dwMemoryLoad%, dwTotalPhys%, dwAvailPhys%
    Field dwTotalPageFile%, dwAvailPageFile%, dwTotalVirtual%, dwAvailVirtual%
End Type
