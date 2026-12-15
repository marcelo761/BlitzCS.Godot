Graphics3D 320,240,32,2
tex = CreateTexture(8,8,1)
brush = CreateBrush()
BrushTexture brush,tex
aliasTex = GetBrushTexture(brush)
FreeTexture tex
buf = TextureBuffer(aliasTex)
LockBuffer buf
WritePixelFast 0,0,$FF804020,buf
UnlockBuffer buf
FreeTexture aliasTex
reacquired = GetBrushTexture(brush)
FreeBrush brush
buf = TextureBuffer(reacquired)
LockBuffer buf
px = ReadPixelFast(0,0,buf) And $FFFFFF
UnlockBuffer buf
If px <> $804020 Then RuntimeError "Brush lost pixels when public texture handles were freed"
FreeTexture reacquired

img = CreateImage(4,4)
SetBuffer ImageBuffer(img)
Color 128,64,32
Rect 0,0,4,4
SetBuffer BackBuffer()
ClearWorld
LockBuffer ImageBuffer(img)
px = ReadPixelFast(1,1,ImageBuffer(img)) And $FFFFFF
UnlockBuffer ImageBuffer(img)
If px <> $804020 Then RuntimeError "ClearWorld discarded a live BASIC image"
FreeImage img
For tick = 1 To 200
    Flip 0
Next
For pass = 1 To 6
    model = LoadMesh("textured.b3d")
    If model = 0 Then RuntimeError "Textured B3D missing"
    If pass = 1 Then
        other = LoadMesh("textured.b3d")
        otherBrush = GetSurfaceBrush(GetSurface(other,1))
        material = GetSurfaceBrush(GetSurface(model,1))
        embedded = GetBrushTexture(material)
        FreeBrush material
        FreeEntity model
        If TextureWidth(embedded) <> 4 Or TextureBuffer(embedded) = 0 Then RuntimeError "Embedded texture lost"
        original = ReadPixel(0,0,TextureBuffer(embedded))
        WritePixel 0,0,original Xor $FFFFFF,TextureBuffer(embedded)
        otherTex = GetBrushTexture(otherBrush)
        If ReadPixel(0,0,TextureBuffer(otherTex)) <> original Then RuntimeError "Shared model texture was mutated"
        FreeTexture otherTex
        FreeBrush otherBrush
        FreeTexture embedded
    EndIf
    ClearWorld
Next
For tick = 1 To 200
    Flip 0
Next
Print "Godot texture lifetime checks passed"
End
