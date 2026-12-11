-- run: select * from handler_codes
create procedure handler_codes returns (code integer, state char(5))
as
declare variable z integer = 0;
declare variable x integer;
begin
  begin
    x = 1 / z;
    when sqlcode -802 do
    begin
      code = sqlcode;
      state = sqlstate;
      suspend;
    end
  end
  begin
    insert into items (id, name) values (1, 'dup');
    when sqlstate '23000' do
    begin
      code = sqlcode;
      state = sqlstate;
      suspend;
    end
  end
end
