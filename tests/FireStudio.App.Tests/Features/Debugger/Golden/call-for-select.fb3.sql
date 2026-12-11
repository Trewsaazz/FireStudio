execute block ("N" INTEGER = ?)
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint)
as
declare variable "TOTAL" INTEGER;
declare variable v integer;
declare variable FS$R0 INTEGER;
declare procedure FS$P1 (FS$DIN integer, "N" INTEGER) returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint, "I" INTEGER)
as
begin
FS$D = FS$DIN;
FS$K = 1; FS$S = 1; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("N" as varchar(64)); suspend;
FS$BODY: while (true) do
begin
begin
FS$K = 2; FS$S = 6; suspend;
i = 1;
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
while (true) do
begin
FS$K = 2; FS$S = 7; suspend;
if (i <= n) then
begin
begin
FS$K = 2; FS$S = 8; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 5; FS$S = 8; suspend;
FS$K = 2; FS$S = 9; suspend;
i = i + 1;
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
end
end
else leave;
end
end
leave FS$BODY;
end
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 4; FS$S = 10; suspend;
FS$K = 9; suspend;
end
begin
FS$D = 0;
FS$K = 1; FS$S = 0; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("N" as varchar(64)); suspend;
begin
FS$K = 2; FS$S = 1; suspend;
total = 0;
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 2; FS$S = 2; suspend;
begin
for select FS$K, FS$D, FS$S, FS$V, FS$T, FS$B, FS$N, FS$L, "I" from FS$P1(1, :n) into :FS$K, :FS$D, :FS$S, :FS$V, :FS$T, :FS$B, :FS$N, :FS$L, :FS$R0 do
begin
if (FS$K = 5) then
begin
FS$D = 0;
"V" = FS$R0;
FS$K = 3; FS$V = 2; FS$T = cast("V" as varchar(64)); suspend;
FS$K = 2; FS$S = 3; suspend;
total = total + v;
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
end
else if (FS$K <> 9) then suspend;
end
FS$D = 0;
end
FS$K = 2; FS$S = 4; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 5; FS$S = 4; suspend;
end
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 4; FS$S = 5; suspend;
end
