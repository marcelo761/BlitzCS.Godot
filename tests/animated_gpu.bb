Graphics3D 320,240,32,2
cam = CreateCamera()
CameraClsColor cam,0,0,0
PositionEntity cam,0,0,-5
m = LoadAnimMesh("triangle.b3d")
EntityFX m,17
EntityColor m,255,0,0
tex = CreateTexture(320,240,1)
For i = 1 To 5
    SetAnimTime m,i
    RenderWorld
    Flip
Next
copy = CopyEntity(m)
HideEntity copy
HideEntity m
SetAnimTime m,6
RenderWorld
Flip
ShowEntity m
For i = 7 To 11
    SetAnimTime m,i
    RenderWorld
    CopyRect 0,0,320,240,0,0,BackBuffer(),TextureBuffer(tex)
    Flip
Next
LockBuffer TextureBuffer(tex)
center = ReadPixelFast(160,120,TextureBuffer(tex)) And $FFFFFF
shifted = ReadPixelFast(190,120,TextureBuffer(tex)) And $FFFFFF
UnlockBuffer TextureBuffer(tex)
If shifted <> $FF0000 Or center <> 0 Then RuntimeError "Animation pixels " + Hex(shifted) + " / " + Hex(center)
FreeEntity m
FreeEntity copy
FreeTexture tex
Print "Godot animated mesh checks passed"
End
