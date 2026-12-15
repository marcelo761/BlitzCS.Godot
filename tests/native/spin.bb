; Drives its parent through the Godot node bridge.
Global frames% = 0
Global other% = 0

PositionEntity Self(), 1, 2, 3

Function OnReady()
	other = FindNode("../Marker")
	Print "spin ready: " + EntityName(Self()) + " marker x=" + EntityX(other)
	SetNodeProperty other, "position", "Vector3(4, 5, 6)"
	SetNodeProperty Self(), "visible", "false"
End Function

Function OnProcess(delta#)
	frames = frames + 1
	If frames <= 10 Then TurnEntity Self(), 0, 9, 0
	If frames = 10 Then Print "spin yaw=" + EntityYaw(Self())
End Function
