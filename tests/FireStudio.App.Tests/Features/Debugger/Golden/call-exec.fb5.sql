execute block ("N" INTEGER = ?)
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint)
as
declare variable "R" INTEGER;
declare variable m integer;
declare variable FS$R0 INTEGER;
declare procedure FS$P1 (FS$DIN integer, "X" INTEGER) returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint, "Y" INTEGER)
as
begin
FS$D = FS$DIN;
FS$K = 1; FS$S = 1; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("X" as varchar(64)); suspend;
FS$BODY: while (true) do
begin
begin
FS$K = 2; FS$S = 5; suspend;
y = x * 2;
FS$K = 3; FS$V = 1; FS$T = cast("Y" as varchar(64)); suspend;
end
leave FS$BODY;
end
FS$K = 3; FS$V = 1; FS$T = cast("Y" as varchar(64)); suspend;
FS$K = 4; FS$S = 6; suspend;
FS$K = 9; suspend;
end
begin
FS$D = 0;
FS$K = 1; FS$S = 0; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("N" as varchar(64)); suspend;
begin
FS$K = 2; FS$S = 1; suspend;
begin
for select FS$K, FS$D, FS$S, FS$V, FS$T, FS$B, FS$N, FS$L, "Y" from FS$P1(1, :n) into :FS$K, :FS$D, :FS$S, :FS$V, :FS$T, :FS$B, :FS$N, :FS$L, :FS$R0 do
if (FS$K = 9) then
begin
"M" = FS$R0;
end
else suspend;
FS$D = 0;
end
FS$K = 3; FS$V = 2; FS$T = cast("M" as varchar(64)); suspend;
FS$K = 2; FS$S = 2; suspend;
r = m + 1;
FS$K = 3; FS$V = 1; FS$T = cast("R" as varchar(64)); suspend;
FS$K = 2; FS$S = 3; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("R" as varchar(64)); suspend;
FS$K = 5; FS$S = 3; suspend;
end
FS$K = 3; FS$V = 1; FS$T = cast("R" as varchar(64)); suspend;
FS$K = 4; FS$S = 4; suspend;
end
