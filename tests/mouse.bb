Graphics 320,240
MoveMouse 100,100
HidePointer
Flip
If MouseXSpeed() <> 1 Or MouseYSpeed() <> -1 Then RuntimeError "Lost fractional input"
Flip
MoveMouse 160,120
If MouseXSpeed() <> 2 Or MouseYSpeed() <> -3 Then RuntimeError "Lost raw input across warp"
Flip
If MouseXSpeed() <> 1 Or MouseYSpeed() <> -1 Then RuntimeError "Lost remainder"
If MouseXSpeed() <> 0 Or MouseYSpeed() <> 0 Then RuntimeError "Repeated input"
ShowPointer
Print "Godot mouse checks passed"
End
