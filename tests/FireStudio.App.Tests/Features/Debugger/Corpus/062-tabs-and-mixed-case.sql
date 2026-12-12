-- run: select * from Mixed_Case_Keywords(2)
Create Procedure Mixed_Case_Keywords (N Integer) Returns (R Integer)
As
Declare Variable I Integer = 0;
Begin
	R = 0;
	While (I < N) Do
	Begin
		I = I + 1;
		R = R + I;
	End
	Suspend;
End
