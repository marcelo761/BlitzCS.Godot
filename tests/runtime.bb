Graphics3D 400,300,0,2
Include "state.bb"
camera = CreateCamera()
PositionEntity camera,0,0,-5
box = CreateCube()
EntityPickMode box,2
If LinePick(0.2,0.1,-5,0,0,10) <> box Then RuntimeError "Polygon picking failed"
If PickedSurface() <> GetSurface(box,1) Then RuntimeError "Incorrect surface"
EntityPickMode box,0
If LinePick(0.2,0.1,-5,0,0,10) <> 0 Then RuntimeError "Stale polygon pick"
EntityPickMode box,2
clone = CopyEntity(box)
PositionEntity clone,4,0,0
If LinePick(4.2,0.1,-5,0,0,10) <> clone Then RuntimeError "Late polygon selection"
If PickedSurface() <> GetSurface(clone,1) Then RuntimeError "Copied polygon points at original surface"
FreeEntity clone
FreeEntity box
model = LoadMesh("Triangle.b3d")
If model = 0 Then RuntimeError "Missing static model"
If CountTriangles(GetSurface(model,1)) <> 1 Then RuntimeError "Triangle count"
FreeEntity model
model = LoadAnimMesh("triangle.b3d")
If AnimLength(model) <> 12 Then RuntimeError "No sequence"
surface = GetSurface(model,1)
other = CopyEntity(model)
Animate model,1,1
UpdateWorld 2
If AnimTime(model) <> 2 Or AnimTime(other) <> 0 Then RuntimeError "Shared playback position"
If surface <> GetSurface(model,1) Then RuntimeError "Surface changed during animation"
FreeEntity other
SetAnimTime model,6
tex = LoadTexture("gfx\tiny.png")
If tex = 0 Then RuntimeError "Texture load failed"
EntityTexture model,tex
FreeTexture tex
icon = LoadImage("GFX\Tiny.png")
If ImageWidth(icon) <> 2 Then RuntimeError "Image lookup failed"
sound = LoadSound("tone.ogg")
If sound = 0 Then RuntimeError "Sound lookup failed"
LoopSound sound
For iteration = 1 To 8
    otherSound = LoadSound("tone.ogg")
    If otherSound = 0 Or otherSound = sound Then RuntimeError "Invalid repeated sound load"
    FreeSound otherSound
Next
channel = PlaySound(sound)
If channel = 0 Then RuntimeError "Missing audio player"
ChannelPan channel,-0.4
PauseChannel channel
If ChannelPlaying(channel) <> 1 Then RuntimeError "Paused channel lost"
ResumeChannel channel
If ChannelPlaying(channel) <> 1 Then RuntimeError "Resumed channel lost"
file = WriteFile("save.bin")
WriteInt file,42
CloseFile file
file = ReadFile("SAVE.BIN")
If ReadInt(file) <> 42 Then RuntimeError "Wrong working directory"
CloseFile file
DeleteFile "save.bin"
timer = CreateTimer(100)
Repeat
    ticks = WaitTimer(timer)
    RenderWorld
    If ticks < 1 Then RuntimeError "Timer did not tick"
    Color 240,80,100
    Rect 4,4,32,12
    Text 10,30,"BlitzCS"
    DrawImage icon,10,70
    CountFrame()
    Flip
Until frames >= 3
FreeTimer timer
StopChannel channel
If ChannelPlaying(channel) <> 0 Then RuntimeError "Stopped channel still playing"
FreeSound sound
FreeImage icon
Print "Godot runtime checks passed"
StopGame()
RuntimeError "End did not unwind the function"

Function StopGame()
    End
End Function
