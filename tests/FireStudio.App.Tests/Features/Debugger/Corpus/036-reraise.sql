-- run: select * from reraise_demo
create procedure reraise_demo returns (r varchar(20))
as
begin
  begin
    begin
      exception e_negative;
      when any do
      begin
        r = 'inner';
        suspend;
        exception;
      end
    end
    when any do
    begin
      r = 'outer';
      suspend;
    end
  end
end
