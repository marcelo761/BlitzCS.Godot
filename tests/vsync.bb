; Flip 0 must not wait for the display; Flip 1 must. Needs a real display (headless gamescope).
Graphics3D 320, 240, 32, 2
cam = CreateCamera()
cube = CreateCube()
PositionEntity cam, 0, 0, -4
Dim rate(1)
For mode = 0 To 1
    For i = 1 To 30
        TurnEntity cube, 1, 1, 0 : RenderWorld : Flip mode
    Next
    t = MilliSecs()
    For i = 1 To 120
        TurnEntity cube, 1, 1, 0 : RenderWorld : Flip mode
    Next
    rate(mode) = 120000 / (MilliSecs() - t + 1)
Next
If rate(0) < rate(1) * 3 / 2 Then RuntimeError "Flip 0 still waits for vsync: " + rate(0) + " vs " + rate(1) + " flips/s"
Print "Godot vsync checks passed (" + rate(0) + " vs " + rate(1) + " flips/s)"
End
