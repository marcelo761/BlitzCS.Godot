; A small unchanged-style Blitz3D game. All objects are Godot nodes.
Graphics3D 960,540,32,2
AppTitle "BlitzCS  /  Orbit"
SetBuffer BackBuffer()
camera = CreateCamera()
PositionEntity camera,0,2.6,-8
CameraRange camera,0.1,100
CameraClsColor camera,11,17,34
CameraZoom camera,1.85
AmbientLight 55,66,100
sun = CreateLight()
RotateEntity sun,35,30,0
LightColor sun,255,240,215
planet = CreateSphere(32)
ScaleEntity planet,1.36,1.36,1.36
EntityColor planet,55,189,210
PointEntity camera,planet
pivot = CreatePivot()
moon = CreateSphere(16,pivot)
PositionEntity moon,2.65,0,0
ScaleEntity moon,0.4,0.4,0.4
EntityColor moon,255,154,90
Include "ring.bb"
CreateRing(pivot)
paused = 0
oldTime = MilliSecs()
Repeat
    now = MilliSecs()
    elapsed = now - oldTime
    oldTime = now
    If KeyHit(57) Then paused = 1 - paused
    If paused = 0 Then TurnEntity pivot,0,elapsed * 0.035,0
    UpdateWorld
    RenderWorld
    Color 84,232,213
    Rect 34,32,22,3
    Text 34,50,"BLITZCS   /   ORBIT"
    Color 181,204,229
    Text 34,486,"SPACE    Pause or resume                ESC    Exit"
    If paused Then Text 854,50,"PAUSED"
    Flip
Until KeyHit(1)
EndGraphics
