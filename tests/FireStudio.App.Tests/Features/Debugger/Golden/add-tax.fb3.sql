execute block ("AMOUNT" NUMERIC(18,2) = ?)
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint, FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets, FS$N double precision, FS$L bigint)
as
declare variable "TOTAL" NUMERIC(18,2);
declare variable rate numeric(5,4);
begin
FS$D = 0;
FS$K = 1; FS$S = 0; suspend;
FS$K = 3; FS$V = 0; FS$T = cast("AMOUNT" as varchar(64)); suspend;
begin
FS$K = 2; FS$S = 1; suspend;
select rate from tax_rates where id = 1 into :rate;
FS$K = 3; FS$V = 2; FS$T = cast("RATE" as varchar(64)); suspend;
FS$K = 2; FS$S = 2; suspend;
total = amount * (1 + rate);
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 2; FS$S = 3; suspend;
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 5; FS$S = 3; suspend;
end
FS$K = 3; FS$V = 1; FS$T = cast("TOTAL" as varchar(64)); suspend;
FS$K = 4; FS$S = 4; suspend;
end
