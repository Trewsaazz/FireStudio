-- engines: fb5
-- run: select * from error_details
create procedure error_details returns (msg varchar(200), code integer)
as
declare variable z integer = 0;
declare variable x integer;
begin
  begin
    x = 1 / z;
    when any do
    begin
      msg = rdb$error(message);
      code = rdb$error(gdscode);
      suspend;
    end
  end
end
