-- run: select * from cursor_reverse
create procedure cursor_reverse returns (id integer)
as
declare variable v integer;
declare c scroll cursor for (select id from items order by id);
begin
  open c;
  fetch last from c into :v;
  while (row_count > 0) do
  begin
    id = v;
    suspend;
    fetch prior from c into :v;
  end
  close c;
end
