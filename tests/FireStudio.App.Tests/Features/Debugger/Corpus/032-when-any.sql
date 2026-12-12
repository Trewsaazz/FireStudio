-- run: select * from safe_divide(1, 0)
create procedure safe_divide (a integer, b integer) returns (r integer, status varchar(10))
as
begin
  begin
    r = a / b;
    status = 'ok';
    when any do
    begin
      r = null;
      status = 'failed';
    end
  end
  suspend;
end
