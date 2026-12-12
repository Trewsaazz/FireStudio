execute block
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint)
as
declare variable "A" VARCHAR(10) = 'x';
declare variable "B" VARCHAR(10);
begin
FS$D = 0;
FS$K = 1; FS$S = 0; suspend;
FS$K = 3; FS$V = 0; FS$T = substring("A" from 1 for 4000); FS$L = char_length("A"); suspend;
begin
FS$K = 2; FS$S = 1; suspend;
begin
FS$K = 2; FS$S = 2; suspend;
insert into log values (:a);
end
FS$K = 2; FS$S = 3; suspend;
b = a;
FS$K = 3; FS$V = 1; FS$T = substring("B" from 1 for 4000); FS$L = char_length("B"); suspend;
end
FS$K = 3; FS$V = 1; FS$T = substring("B" from 1 for 4000); FS$L = char_length("B"); suspend;
FS$K = 4; FS$S = 4; suspend;
end
