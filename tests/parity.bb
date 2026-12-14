Graphics3D 320,240,32,2
If CountHostIPs("127.0.0.1") <> 1 Then RuntimeError "IPv4 lookup"
ip = HostIP(1)
If DottedIP(ip) <> "127.0.0.1" Then RuntimeError "IPv4 order"
sender = CreateUDPStream()
receiver = CreateUDPStream()
If sender = 0 Or receiver = 0 Then RuntimeError "UDP bind"
UDPTimeouts 500
WriteInt sender,12345
SendUDPMsg sender,ip,UDPStreamPort(receiver)
If RecvUDPMsg(receiver) <> ip Then RuntimeError "UDP sender"
If UDPMsgPort(receiver) <> UDPStreamPort(sender) Then RuntimeError "UDP port"
If ReadInt(receiver) <> 12345 Then RuntimeError "UDP stream"
If Eof(receiver) <> 1 Then RuntimeError "UDP packet boundary"
CloseUDPStream sender
CloseUDPStream receiver
UDPTimeouts 0
If JoyType(-1) <> 0 Or JoyDown(1,-1) <> 0 Or JoyHit(1,-1) <> 0 Then RuntimeError "Disconnected pad"
If JoyXDir(-1) <> 0 Or JoyWait(-1) <> 0 Or JoyHat(-1) <> 0 Then RuntimeError "Disconnected joystick"
FlushJoy
camera = CreateCamera()
CameraFogColor camera,1.25,2.5,3.75
If EntityClass(camera) <> "Camera" Then RuntimeError "Camera class"
pivot = CreatePivot()
PositionEntity pivot,1,2,3
mesh = CreateMesh(pivot)
If EntityClass(mesh) <> "Mesh" Then RuntimeError "Mesh class"
If GetMatElement(mesh,3,2) <> 3 Then RuntimeError "Matrix translation"
surf = CreateSurface(mesh)
v = AddVertex(surf,0,0,0)
VertexNormal surf,v,0,0,1
VertexColor surf,v,0,0,0
LightMesh mesh,80,0,0,1,0,0,2
If Abs(VertexRed(surf,v)-40)>0.1 Then RuntimeError "Vertex lighting"
ClearTextureFilters
TextureFilter ".PNG",4
tex = LoadTexture("GFX/tiny.png")
If tex = 0 Then RuntimeError "Filtered texture"
FreeTexture tex
If OpenMovie("missing-movie.avi") <> 0 Then RuntimeError "Missing movie"
ground = CreateTerrain(4)
If TerrainSize(ground) <> 4 Or EntityClass(ground) <> "Terrain" Then RuntimeError "Terrain"
ModifyTerrain ground,0,0,1,1
If TerrainHeight(ground,4,4) <> 1 Then RuntimeError "Periodic terrain"
ScaleEntity ground,2,4,2
PositionEntity ground,10,2,10
If Abs(TerrainY(ground,11,12,11)-3)>0.01 Then RuntimeError "Terrain projection"
TerrainShading ground,1
TerrainDetail ground,8,1
If CountTriangles(GetSurface(ground,1)) <> 8 Then RuntimeError "Terrain detail"
FreeEntity ground
ground = LoadTerrain("GFX/tiny.dc")
If TerrainSize(ground) <> 4 Then RuntimeError "Terrain image size"
FreeEntity ground
actor = LoadMD2("triangle.md2")
If MD2AnimLength(actor) <> 2 Or EntityClass(actor) <> "MD2" Then RuntimeError "MD2 model"
other = CopyEntity(actor)
AnimateMD2 actor,3,0.5
UpdateWorld
If MD2AnimTime(actor) <> 0.5 Or MD2Animating(actor) <> 1 Then RuntimeError "MD2 playback"
If VertexX(GetSurface(actor,1),0) <> 2 Or VertexX(GetSurface(other,1),0) <> 0 Then RuntimeError "MD2 copied positions"
UpdateWorld
If MD2Animating(actor) <> 0 Then RuntimeError "MD2 stop"
FreeEntity other
FreeEntity actor
Locate 4,8
Write "Cursor"
img = CreateImage(4,2)
HandleImage img,1,0
TFormFilter 0
TFormImage img,0,1,-1,0
If ImageWidth(img) <> 2 Or ImageHeight(img) <> 4 Then RuntimeError "TFormImage bounds"
If ImageXHandle(img) <> 2 Or ImageYHandle(img) <> 1 Then RuntimeError "TFormImage handle"
FreeImage img
TFormFilter 1
original = CreateCube()
clone = CopyEntity(original)
originalSurface = GetSurface(original,1)
cloneSurface = GetSurface(clone,1)
originalX# = VertexX(originalSurface,0)
VertexCoords cloneSurface,0,42,0,0
If VertexX(originalSurface,0) <> originalX Then RuntimeError "Clone wrote into original vertices"
FlipMesh original
If TriangleVertex(originalSurface,0,1) = TriangleVertex(cloneSurface,0,1) Then RuntimeError "Original wrote into clone triangles"
FreeEntity original
If VertexX(cloneSurface,0) <> 42 Then RuntimeError "Clone lost its geometry"
FreeEntity clone
leftMesh = CreateCube()
rightMesh = CreateCube()
PositionEntity rightMesh,1,0,0
If MeshesIntersect(leftMesh,rightMesh) = 0 Then RuntimeError "Intersecting mesh pair"
PositionEntity rightMesh,4,0,0
If MeshesIntersect(leftMesh,rightMesh) <> 0 Then RuntimeError "Separated mesh pair"
listener = CreateListener(camera)
If EntityClass(listener) <> "Listener" Then RuntimeError "Spatial listener"
sample3d = Load3DSound("tone.ogg")
If sample3d = 0 Then RuntimeError "3D audio"
channel3d = EmitSound(sample3d,rightMesh)
If channel3d = 0 Then RuntimeError "Spatial channel"
PositionEntity rightMesh,2,0,1
UpdateWorld
StopChannel channel3d
FreeSound sample3d
FreeEntity listener
FreeEntity leftMesh
FreeEntity rightMesh
Print "Godot command parity checks passed"
End
