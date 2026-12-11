-- run: select * from fs_names(3)
create procedure fs_names (fs$n integer) returns (fs$k integer, fs$s integer)
as
declare variable fs$d integer = 2;
begin
  fs$k = fs$n * fs$d;
  fs$s = fs$k + 1;
  suspend;
end
