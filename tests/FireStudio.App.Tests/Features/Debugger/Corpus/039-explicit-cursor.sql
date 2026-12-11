-- run: select * from cursor_walk
create procedure cursor_walk returns (id integer, name varchar(30))
as
declare c cursor for (select id, name from items order by id);
begin
  open c;
  while (true) do
  begin
    fetch c into :id, :name;
    if (row_count = 0) then leave;
    suspend;
  end
  close c;
end
