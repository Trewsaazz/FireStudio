-- run: select * from remove_empty
create procedure remove_empty returns (removed integer)
as
begin
  delete from items where qty = 0;
  removed = row_count;
  suspend;
end
