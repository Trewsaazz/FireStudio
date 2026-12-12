execute block
returns (FS1$K smallint, FS1$D integer, FS1$S integer, FS1$V smallint, FS1$T varchar(4000) character set utf8, FS1$B varchar(4000) character set octets, FS1$N double precision, FS1$L bigint)
as
declare variable "R" INTEGER;
declare variable fs$k integer;
begin
FS1$D = 0;
FS1$K = 1; FS1$S = 0; suspend;
begin
FS1$K = 2; FS1$S = 1; suspend;
fs$k = 1;
FS1$K = 3; FS1$V = 1; FS1$T = cast("FS$K" as varchar(64)); suspend;
FS1$K = 2; FS1$S = 2; suspend;
r = fs$k;
FS1$K = 3; FS1$V = 0; FS1$T = cast("R" as varchar(64)); suspend;
end
FS1$K = 3; FS1$V = 0; FS1$T = cast("R" as varchar(64)); suspend;
FS1$K = 4; FS1$S = 3; suspend;
end
