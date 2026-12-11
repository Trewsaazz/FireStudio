execute block ("N" INTEGER = ?)
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint)
as
declare variable "I" INTEGER;
declare variable i integer = 0;
begin
FS$D = 0;
FS$K = 1; FS$S = 0; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("N" as varchar(64)); suspend;
FS$K = 3; FS$V = 2; FS$T = cast("I" as varchar(64)); suspend;
begin
"LP":
while (true) do
begin
FS$K = 2; FS$S = 1; suspend;
if (i < n) then
begin
begin
FS$K = 2; FS$S = 2; suspend;
i = i + 1;
FS$K = 3; FS$V = 2; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 2; FS$S = 3; suspend;
if (i = 3) then
begin
FS$K = 2; FS$S = 4; suspend;
leave lp;
end
end
end
else leave;
end
FS$K = 2; FS$S = 5; suspend;
for select id from t into :i do
begin
FS$K = 3; FS$V = 2; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 2; FS$S = 6; suspend;
if (i > 2) then
begin
FS$K = 2; FS$S = 7; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 10; FS$S = 7; suspend;
exit;
end
end
when any do
begin
FS$K = 6; FS$D = 0; FS$S = 8; FS$L = gdscode; FS$T = cast(sqlstate as varchar(5)) || '|' || coalesce(rdb$error(message), ''); suspend;
begin
FS$K = 2; FS$S = 9; suspend;
i = -1;
FS$K = 3; FS$V = 2; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 2; FS$S = 10; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 5; FS$S = 10; suspend;
end
end
end
FS$K = 3; FS$V = 1; FS$T = cast("I" as varchar(64)); suspend;
FS$K = 4; FS$S = 11; suspend;
end
