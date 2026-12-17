; Plays a movie through the BlitzMovie userlib commands, the way SCP: Containment Breach
; plays its startup videos: read the size, create a matching image and decode into it.
Graphics3D 320,240,32,2
If BlitzMovie_Open("blitzmovie.avi") = 0 Then RuntimeError "BlitzMovie open"
w = BlitzMovie_GetWidth()
h = BlitzMovie_GetHeight()
BlitzMovie_Close()
If w <> 16 Or h <> 12 Then RuntimeError "BlitzMovie size " + w + "x" + h
image = CreateImage(w, h)
If BlitzMovie_OpenDecodeToImage("blitzmovie.avi", image, False) = 0 Then RuntimeError "BlitzMovie decode"
BlitzMovie_Play()
For i = 1 To 5
	Cls
	DrawImage image, 0, 0
	Flip
Next
BlitzMovie_Stop()
BlitzMovie_Close()
FreeImage image
Print "Godot BlitzMovie checks passed"
End
