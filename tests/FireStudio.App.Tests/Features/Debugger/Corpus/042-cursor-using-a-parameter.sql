-- run: select * from category_names('B')
create procedure category_names (cat varchar(10)) returns (name varchar(30))
as
declare c cursor for (select name from items where category = :cat order by id);
begin
  open c;
  while (true) do
  begin
    fetch c into :name;
    if (row_count = 0) then leave;
    suspend;
  end
  close c;
end
