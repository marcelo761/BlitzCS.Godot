Graphics3D 320,240,32,2
m = OpenMovie("movie.avi")
If m = 0 Then RuntimeError "Movie open"
If MovieWidth(m) <> 16 Or MovieHeight(m) <> 12 Then RuntimeError "Movie size"
If MoviePlaying(m) <> 1 Then RuntimeError "Movie playing"
If DrawMovie(m,4,4,32,24) <> 1 Then RuntimeError "Movie scaled draw"
Flip
If DrawMovie(m) <> 1 Then RuntimeError "Movie original draw"
Flip
CloseMovie m
If MoviePlaying(m) <> 0 Then RuntimeError "Movie close"
Print "Godot movie checks passed"
End
