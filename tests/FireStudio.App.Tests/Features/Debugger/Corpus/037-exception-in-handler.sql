-- run: select * from handler_raises
create procedure handler_raises returns (r varchar(20))
as
begin
  begin
    begin
      exception e_negative;
      when any do
        exception e_fmt using (1, 'handler');
    end
    when exception e_fmt do
    begin
      r = 'caught second';
      suspend;
    end
  end
end
