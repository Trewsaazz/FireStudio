-- engines: fb5
-- run: select * from wide_types
create procedure wide_types returns (a int128, b decfloat(16), c timestamp with time zone)
as
begin
  a = cast(1234567890123456789012345 as int128);
  b = cast(1.5 as decfloat(16));
  c = timestamp '2024-01-02 03:04:05 UTC';
  suspend;
end
