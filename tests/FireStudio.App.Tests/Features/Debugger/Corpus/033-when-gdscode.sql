-- run: select * from dup_insert
create procedure dup_insert returns (status varchar(20))
as
begin
  insert into items (id, name) values (1, 'dup');
  status = 'inserted';
  suspend;
  when gdscode unique_key_violation, gdscode no_dup do
  begin
    status = 'duplicate';
    suspend;
  end
end
