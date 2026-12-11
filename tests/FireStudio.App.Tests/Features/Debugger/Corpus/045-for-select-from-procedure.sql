-- run: select * from relay_rows(3)
create procedure relay_rows (n integer) returns (i integer, d integer)
as
begin
  for select i from helper_rows(:n) into :i do
  begin
    select y from helper_double(:i) into :d;
    suspend;
  end
end
