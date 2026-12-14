Function CreateRing(parent)
    For i = 0 To 47
        angle# = i * 7.5
        piece = CreateCube(parent)
        PositionEntity piece,2.1 * Cos(angle),0,2.1 * Sin(angle)
        ScaleEntity piece,0.038,0.022,0.09
        RotateEntity piece,0,-angle,0
        EntityColor piece,168,178,255
    Next
End Function
